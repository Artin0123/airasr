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
        // 連線還沒準備好時先排隊的音訊。容量涵蓋整段最長錄音，連線再慢，開頭講的話也不會被丟掉
        private const int MaxQueuedChunks =
            (AudioCapture.MaxRecordSeconds * 1000 + AudioCapture.TailMs) / AudioCapture.ChunkMs + 1;
        private const int ConnectTimeoutMs = Net.TimeoutSeconds * 1000;
        // 送出結束訊號後等完成訊號的上限。實測最壞情況（音訊一次灌完）定稿約在結束訊號後 3 秒才到
        private const int FinishTotalWaitMs = 5000;
        // 收過文字、之後一直沒有新訊息時視為完成的等待（沒有其他完成訊號時的退路，與 zenasr 相同）
        private const int FinishSilenceMs = 4000;
        // 送出排隊音訊與結束訊號的上限（60 秒錄音一次送完也遠低於這個時間）
        private const int SendDrainMs = 5000;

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
        // 我們自己開始關閉連線之後，接收端因此丟出的例外不是錯誤；在這之前（含按了結束、還在等最後幾句時）的錯誤照常回報
        private volatile bool _closeInitiated;
        private volatile bool _disposed;
        // Gemini Live 沒有「全部完成」事件，結束訊號之後連線也不會自己關閉。完成的判斷照 zenasr 實測過的規則：
        // - 結束訊號之後收到的 generationComplete 才算完成；之前的屬於錄音中途的語音回合，後面可能還有定稿要來
        // - 候選完成：結束前同一回合已收到定稿與 generationComplete，之後沒有再送出有聲的音訊，按結束時就不用再等
        // - 收過文字、自按結束或最後一則訊息起 FinishSilenceMs 沒有新訊息
        private readonly object _turnLock = new object();
        private volatile bool _endSent;
        private volatile bool _completeAfterEnd;
        private bool _pendingFinal;   // 收過、還沒被 generationComplete 認領的定稿
        private bool _candidate;      // 候選完成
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

            if (!Providers.IsRealtimeSourceReady(_settings))
            {
                RaiseError("尚未設定即時轉寫來源");
                return;
            }
            RealtimeSourceConfig rt = _settings.sources.realtime.google;

            _recvThread = new Thread(delegate() { RunReceiveLoop(rt); });
            _recvThread.IsBackground = true;
            _recvThread.Start();

            _sendThread = new Thread(RunSendLoop);
            _sendThread.IsBackground = true;
            _sendThread.Start();
        }

        // voiced：這一段有聲音（AudioCapture.IsVoiced）。送出有聲的音訊會作廢候選完成：後面可能還有新的一句要轉寫
        public void SendAudioChunk(byte[] pcmChunk, bool voiced)
        {
            if (_disposed || _finishing || pcmChunk == null || pcmChunk.Length == 0)
            {
                return;
            }
            if (voiced)
            {
                lock (_turnLock) _candidate = false;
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

        // spoke：這次有講話（錄音的最大音量達到說話門檻）。整段都沒講話時不用等任何結果，送完結束訊號就關閉
        public void FinishAndWait(bool spoke)
        {
            if (_disposed) return;

            _finishing = true;
            Interlocked.Exchange(ref _finishStartedTicks, DateTime.UtcNow.Ticks);
            try { _sendSignal.Set(); } catch { }

            if (!spoke && !_receivedAnyTranscript)
            {
                if (_setupReadyEvent.IsSet) _sendDoneEvent.Wait(SendDrainMs);
                TryCloseSocketGracefully();
                return;
            }

            // 有講話但連線還沒就緒（例如網路慢、一開始就講完按結束）：排隊的音訊要等連上才送得出去，等到連線逾時為止
            if (!WaitUntilSetupOrClosed(ConnectTimeoutMs) || !_sendDoneEvent.Wait(SendDrainMs))
            {
                TryCloseSocketGracefully();
                return;
            }

            lock (_turnLock)
            {
                if (_candidate)
                {
                    // 最後一句在按結束前就已經定稿，之後沒有再講話：不用等
                    TryCloseSocketGracefully();
                    return;
                }
            }

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(FinishTotalWaitMs);
            while (!_disposed && !_completeAfterEnd && !_serverClosed)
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

        private bool WaitUntilSetupOrClosed(int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!_disposed && !_serverClosed && DateTime.UtcNow < deadline)
            {
                if (_setupReadyEvent.Wait(100)) return true;
            }
            return _setupReadyEvent.IsSet;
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
                JavaScriptSerializer recvSerializer = Net.CreateSerializer();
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
                            if (!normal && !_closeInitiated && !_disposed)
                            {
                                string reason = Providers.MaskSecret(result.CloseStatusDescription ?? "", _apiKey);
                                int codeNum = status.HasValue ? (int)status.Value : 0;
                                // 與單次的格式一致：第一行是關閉代碼，第二行是伺服器給的原因
                                string errMsg = string.IsNullOrWhiteSpace(reason)
                                    ? codeNum.ToString()
                                    : codeNum + "\n" + reason.Trim();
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
                if (!_closeInitiated && !_disposed)
                {
                    string msg = Providers.DescribeException(ex, _apiKey);
                    if (string.IsNullOrWhiteSpace(msg)) msg = "即時連線失敗";
                    RaiseError(msg);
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
                // 連線就緒前音訊都在排隊；按了結束也照樣等，要不要放棄由 FinishAndWait 決定（它會關閉連線）
                while (!_disposed && !_serverClosed && !_setupReadyEvent.IsSet)
                {
                    _setupReadyEvent.Wait(100);
                }

                JavaScriptSerializer serializer = Net.CreateSerializer();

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
                            MarkEndSent();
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
                if (!_closeInitiated && !_disposed)
                {
                    RaiseError("音訊傳送失敗\n" + Providers.DescribeException(ex, _apiKey));
                }
            }
            finally
            {
                _sendDoneEvent.Set();
            }
        }

        internal void HandleServerMessage(JavaScriptSerializer serializer, string json)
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

                object serverContentObj;
                if (root.TryGetValue("serverContent", out serverContentObj))
                {
                    Dictionary<string, object> sc = serverContentObj as Dictionary<string, object>;
                    if (sc != null)
                    {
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
                            lock (_turnLock) _pendingFinal = true;
                            Action<string> h = OnFinalText;
                            if (h != null) h(finalText);
                        }

                        if (IsTrueField(sc, "generationComplete")) OnGenerationComplete();
                    }
                }
            }
            catch
            {
            }
        }

        // 在送出結束訊號之前呼叫：之後收到的 generationComplete 才算完成
        internal void MarkEndSent()
        {
            lock (_turnLock) _endSent = true;
        }

        internal bool CandidateComplete
        {
            get { lock (_turnLock) return _candidate; }
        }

        internal bool CompleteAfterEnd
        {
            get { return _completeAfterEnd; }
        }

        private void OnGenerationComplete()
        {
            lock (_turnLock)
            {
                if (_endSent)
                {
                    _completeAfterEnd = true;
                }
                else if (_pendingFinal)
                {
                    // 錄音中途的語音回合完成，同一回合有定稿才算候選完成；沒有定稿的（例如純靜音的回合）不算
                    _candidate = true;
                }
                _pendingFinal = false;
            }
            _finishSignalEvent.Set();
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
            if (Providers.HasExplicitLang(rt.lang))
            {
                inputAudioTranscription["languageCodes"] = new string[] { rt.lang };
            }

            Dictionary<string, object> setup = new Dictionary<string, object>();
            setup["model"] = model;
            setup["generationConfig"] = genConfig;
            setup["inputAudioTranscription"] = inputAudioTranscription;

            Dictionary<string, object> root = new Dictionary<string, object>();
            root["setup"] = setup;

            JavaScriptSerializer serializer = Net.CreateSerializer();
            return serializer.Serialize(root);
        }

        private static string BuildAudioChunkJson(JavaScriptSerializer serializer, byte[] pcmChunk)
        {
            Dictionary<string, object> audio = new Dictionary<string, object>();
            audio["mimeType"] = "audio/pcm;rate=" + AudioCapture.SampleRate;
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
            _closeInitiated = true;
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
            _closeInitiated = true;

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
