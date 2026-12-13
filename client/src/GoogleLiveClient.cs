using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public sealed class GoogleLiveClient : IDisposable
    {
        private const int MaxQueuedChunks = 50; // ~5 seconds of 100ms chunks
        private const int ConnectTimeoutMs = 15000;
        private const int FinishTotalWaitMs = 5000;
        private const int FinishSilenceMs = 4000;

        public event Action<string> OnInterimText;
        public event Action<string> OnFinalText;
        public event Action<string> OnError;

        private readonly CloudSettings _settings;
        private readonly bool _useVocab;
        private readonly string _apiKey;

        private readonly ClientWebSocket _ws = new ClientWebSocket();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ConcurrentQueue<byte[]> _audioQueue = new ConcurrentQueue<byte[]>();
        private readonly AutoResetEvent _sendSignal = new AutoResetEvent(false);
        private readonly ManualResetEventSlim _setupReadyEvent = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _sendDoneEvent = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _finishSignalEvent = new ManualResetEventSlim(false);

        private Thread _recvThread;
        private Thread _sendThread;

        private volatile bool _finishing;
        private volatile bool _disposed;
        private volatile bool _generationComplete;
        private volatile bool _serverClosed;
        private volatile bool _receivedAnyTranscript;
        private int _errorRaised;
        private long _finishStartedTicks;
        private long _lastMessageTicks;

        public GoogleLiveClient(CloudSettings settings, bool useVocab)
        {
            _settings = settings;
            _useVocab = useVocab;
            _apiKey = (settings != null &&
                       settings.sources != null &&
                       settings.sources.realtime != null &&
                       settings.sources.realtime.google != null &&
                       settings.sources.realtime.google.key != null)
                ? settings.sources.realtime.google.key.Trim()
                : "";
        }

        public void Start()
        {
            if (_disposed) return;

            RealtimeSourceConfig rt = (_settings != null &&
                                       _settings.sources != null &&
                                       _settings.sources.realtime != null)
                ? _settings.sources.realtime.google
                : null;

            if (rt == null ||
                string.IsNullOrWhiteSpace(rt.endpoint) ||
                string.IsNullOrWhiteSpace(rt.key) ||
                string.IsNullOrWhiteSpace(rt.model))
            {
                RaiseError("尚未設定即時轉寫來源");
                return;
            }

            _recvThread = new Thread(delegate() { RunReceiveLoop(rt); });
            _recvThread.IsBackground = true;
            _recvThread.Start();

            _sendThread = new Thread(RunSendLoop);
            _sendThread.IsBackground = true;
            _sendThread.Start();
        }

        public void SendAudioChunk(byte[] pcmChunk)
        {
            if (_disposed || _finishing || pcmChunk == null || pcmChunk.Length == 0)
            {
                return;
            }

            byte[] copy = new byte[pcmChunk.Length];
            Buffer.BlockCopy(pcmChunk, 0, copy, 0, pcmChunk.Length);

            while (_audioQueue.Count >= MaxQueuedChunks)
            {
                byte[] dropped;
                if (!_audioQueue.TryDequeue(out dropped)) break;
            }

            _audioQueue.Enqueue(copy);
            try { _sendSignal.Set(); } catch { }
        }

        public void FinishAndWait()
        {
            if (_disposed) return;

            _finishing = true;
            Interlocked.Exchange(ref _finishStartedTicks, DateTime.UtcNow.Ticks);
            try { _sendSignal.Set(); } catch { }

            if (_setupReadyEvent.IsSet)
            {
                _sendDoneEvent.Wait(1500);
            }
            else if (!_setupReadyEvent.Wait(500))
            {
                TryCloseSocketGracefully();
                return;
            }

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(FinishTotalWaitMs);
            while (!_disposed && !_generationComplete && !_serverClosed)
            {
                DateTime now = DateTime.UtcNow;
                if (now >= deadline)
                {
                    break;
                }

                if (_receivedAnyTranscript)
                {
                    long finishTicks = Interlocked.Read(ref _finishStartedTicks);
                    long lastMsgTicks = Interlocked.Read(ref _lastMessageTicks);
                    long refTicks = Math.Max(finishTicks, lastMsgTicks);
                    double silenceMs = (now.Ticks - refTicks) / (double)TimeSpan.TicksPerMillisecond;
                    if (silenceMs >= FinishSilenceMs)
                    {
                        break;
                    }
                }

                _finishSignalEvent.Wait(100);
            }

            TryCloseSocketGracefully();
        }

        private void RunReceiveLoop(RealtimeSourceConfig rt)
        {
            try
            {
                Uri uri = BuildWebSocketUri(rt.endpoint.Trim(), _apiKey);
                using (CancellationTokenSource connectCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                {
                    connectCts.CancelAfter(ConnectTimeoutMs);
                    _ws.ConnectAsync(uri, connectCts.Token).GetAwaiter().GetResult();
                }

                string setupJson = BuildSetupJson(rt);
                SendTextFrame(setupJson);

                byte[] buffer = new byte[16384];
                JavaScriptSerializer recvSerializer = new JavaScriptSerializer();
                recvSerializer.MaxJsonLength = 16 * 1024 * 1024;
                using (MemoryStream msgStream = new MemoryStream())
                {
                    while (!_disposed && !_cts.IsCancellationRequested && _ws.State == WebSocketState.Open)
                    {
                        WebSocketReceiveResult result = _ws
                            .ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token)
                            .GetAwaiter()
                            .GetResult();

                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            _serverClosed = true;
                            _finishSignalEvent.Set();

                            WebSocketCloseStatus? status = result.CloseStatus;
                            bool normal = status.HasValue && status.Value == WebSocketCloseStatus.NormalClosure;
                            if (!normal && !_finishing && !_disposed)
                            {
                                string reason = Providers.MaskSecret(result.CloseStatusDescription ?? "", _apiKey);
                                int codeNum = status.HasValue ? (int)status.Value : 0;
                                string errMsg = string.IsNullOrWhiteSpace(reason)
                                    ? string.Format("即時連線中斷 ({0})", codeNum)
                                    : string.Format("即時連線中斷 ({0})：{1}", codeNum, reason);
                                RaiseError(errMsg);
                            }
                            break;
                        }

                        if (result.Count > 0)
                        {
                            msgStream.Write(buffer, 0, result.Count);
                        }

                        if (result.EndOfMessage)
                        {
                            string json = Encoding.UTF8.GetString(msgStream.ToArray());
                            msgStream.SetLength(0);
                            HandleServerMessage(recvSerializer, json);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _serverClosed = true;
                _finishSignalEvent.Set();
            }
            catch (Exception ex)
            {
                _serverClosed = true;
                _finishSignalEvent.Set();
                if (!_finishing && !_disposed)
                {
                    string msg = Providers.MaskSecret(ex.Message ?? "", _apiKey);
                    if (string.IsNullOrWhiteSpace(msg)) msg = "即時連線失敗";
                    RaiseError("即時連線失敗：" + msg);
                }
            }
            finally
            {
                _serverClosed = true;
                _finishSignalEvent.Set();
                try { _sendSignal.Set(); } catch { }
            }
        }

        private void RunSendLoop()
        {
            try
            {
                while (!_disposed && !_serverClosed && !_setupReadyEvent.IsSet)
                {
                    if (_finishing && !_setupReadyEvent.IsSet)
                    {
                        // Give setup a short window before aborting
                        if (!_setupReadyEvent.Wait(500)) return;
                    }
                    else
                    {
                        _setupReadyEvent.Wait(100);
                    }
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 16 * 1024 * 1024;

                while (!_disposed && !_serverClosed && _ws.State == WebSocketState.Open)
                {
                    byte[] chunk;
                    while (_audioQueue.TryDequeue(out chunk))
                    {
                        if (_disposed || _serverClosed || _ws.State != WebSocketState.Open)
                        {
                            return;
                        }
                        string audioJson = BuildAudioChunkJson(serializer, chunk);
                        SendTextFrame(audioJson);
                    }

                    if (_finishing)
                    {
                        if (_ws.State == WebSocketState.Open)
                        {
                            SendTextFrame("{\"realtimeInput\":{\"audioStreamEnd\":true}}");
                        }
                        break;
                    }

                    _sendSignal.WaitOne(100);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_finishing && !_disposed)
                {
                    string msg = Providers.MaskSecret(ex.Message ?? "", _apiKey);
                    RaiseError("即時音訊傳送失敗：" + msg);
                }
            }
            finally
            {
                _sendDoneEvent.Set();
            }
        }

        private void HandleServerMessage(JavaScriptSerializer serializer, string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return;
            Interlocked.Exchange(ref _lastMessageTicks, DateTime.UtcNow.Ticks);

            try
            {
                Dictionary<string, object> root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return;

                if (root.ContainsKey("setupComplete"))
                {
                    _setupReadyEvent.Set();
                    try { _sendSignal.Set(); } catch { }
                }

                if (IsTrueField(root, "generationComplete"))
                {
                    _generationComplete = true;
                    _finishSignalEvent.Set();
                }

                object serverContentObj;
                if (root.TryGetValue("serverContent", out serverContentObj))
                {
                    Dictionary<string, object> sc = serverContentObj as Dictionary<string, object>;
                    if (sc != null)
                    {
                        if (IsTrueField(sc, "generationComplete"))
                        {
                            _generationComplete = true;
                            _finishSignalEvent.Set();
                        }

                        string interim = ExtractNestedText(sc, "interimInputTranscription");
                        if (!string.IsNullOrEmpty(interim))
                        {
                            _receivedAnyTranscript = true;
                            Action<string> h = OnInterimText;
                            if (h != null) h(interim);
                        }

                        string finalText = ExtractNestedText(sc, "inputTranscription");
                        if (!string.IsNullOrEmpty(finalText))
                        {
                            _receivedAnyTranscript = true;
                            Action<string> h = OnFinalText;
                            if (h != null) h(finalText);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private string BuildSetupJson(RealtimeSourceConfig rt)
        {
            string model = rt.model.Trim();
            if (!model.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            {
                model = "models/" + model;
            }

            Dictionary<string, object> genConfig = new Dictionary<string, object>();
            genConfig["responseModalities"] = new string[] { "TEXT" };

            Dictionary<string, object> inputAudioTranscription = new Dictionary<string, object>();
            if (_useVocab && _settings != null && _settings.vocab != null)
            {
                List<string> vocabTerms = Providers.ParseVocab(_settings.vocab.text);
                if (vocabTerms.Count > 0)
                {
                    inputAudioTranscription["customVocabulary"] = vocabTerms.ToArray();
                }
            }
            if (!string.IsNullOrWhiteSpace(rt.lang) &&
                !string.Equals(rt.lang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            {
                inputAudioTranscription["languageCodes"] = new string[] { rt.lang.Trim() };
            }

            Dictionary<string, object> setup = new Dictionary<string, object>();
            setup["model"] = model;
            setup["generationConfig"] = genConfig;
            setup["inputAudioTranscription"] = inputAudioTranscription;

            Dictionary<string, object> root = new Dictionary<string, object>();
            root["setup"] = setup;

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            return serializer.Serialize(root);
        }

        private static string BuildAudioChunkJson(JavaScriptSerializer serializer, byte[] pcmChunk)
        {
            Dictionary<string, object> audio = new Dictionary<string, object>();
            audio["mimeType"] = "audio/pcm;rate=16000";
            audio["data"] = Convert.ToBase64String(pcmChunk);

            Dictionary<string, object> realtimeInput = new Dictionary<string, object>();
            realtimeInput["audio"] = audio;

            Dictionary<string, object> root = new Dictionary<string, object>();
            root["realtimeInput"] = realtimeInput;

            return serializer.Serialize(root);
        }

        private static Uri BuildWebSocketUri(string endpoint, string apiKey)
        {
            string sep = endpoint.IndexOf('?') >= 0 ? "&" : "?";
            string full = endpoint + sep + "key=" + Uri.EscapeDataString(apiKey);
            return new Uri(full);
        }

        private void SendTextFrame(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token)
                .GetAwaiter()
                .GetResult();
        }

        private static string ExtractNestedText(Dictionary<string, object> parent, string key)
        {
            object childObj;
            if (!parent.TryGetValue(key, out childObj)) return "";
            Dictionary<string, object> child = childObj as Dictionary<string, object>;
            if (child == null) return "";
            object textObj;
            if (!child.TryGetValue("text", out textObj) || textObj == null) return "";
            return textObj.ToString();
        }

        private static bool IsTrueField(Dictionary<string, object> dict, string key)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return false;
            if (val is bool) return (bool)val;
            return string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }

        private void RaiseError(string message)
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _errorRaised, 1) != 0) return;

            string safe = Providers.MaskSecret(message ?? "即時轉寫失敗", _apiKey);
            Action<string> err = OnError;
            if (err != null) err(safe);
        }

        private void TryCloseSocketGracefully()
        {
            try
            {
                if (_ws.State == WebSocketState.Open || _ws.State == WebSocketState.CloseReceived)
                {
                    using (CancellationTokenSource closeCts = new CancellationTokenSource(500))
                    {
                        _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", closeCts.Token)
                            .GetAwaiter()
                            .GetResult();
                    }
                }
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _finishing = true;

            try { _cts.Cancel(); } catch { }
            try { _sendSignal.Set(); } catch { }
            try { _setupReadyEvent.Set(); } catch { }
            try { _finishSignalEvent.Set(); } catch { }
            try { _sendDoneEvent.Set(); } catch { }

            try { if (_recvThread != null && _recvThread.IsAlive && Thread.CurrentThread != _recvThread) _recvThread.Join(200); } catch { }
            try { if (_sendThread != null && _sendThread.IsAlive && Thread.CurrentThread != _sendThread) _sendThread.Join(200); } catch { }

            try { _ws.Dispose(); } catch { }
            try { _cts.Dispose(); } catch { }
            try { _sendSignal.Dispose(); } catch { }
            try { _setupReadyEvent.Dispose(); } catch { }
            try { _sendDoneEvent.Dispose(); } catch { }
            try { _finishSignalEvent.Dispose(); } catch { }
        }
    }
}
