using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Windows.Forms;

namespace AirAsrClient
{
    public sealed class DictationController : IDisposable
    {
        private enum State
        {
            Idle,
            ListeningSingle,
            ProcessingSingle,
            ListeningRealtime,
            ClosingRealtime
        }

        private sealed class PasteJob
        {
            public string Text;
            public string WriteMethod;
            public LogEntry Entry;
        }

        private readonly LocalConfig _config;
        private CloudCache _cache;
        private readonly CapsuleForm _capsule;
        private readonly Control _uiDispatcher;
        private HotkeyManager _hotkey;
        private AudioCapture _capture;
        private GoogleLiveClient _liveClient;
        private System.Windows.Forms.Timer _maxTimer;

        private readonly ConcurrentQueue<PasteJob> _pasteQueue = new ConcurrentQueue<PasteJob>();
        private readonly AutoResetEvent _pasteSignal = new AutoResetEvent(false);
        private readonly Thread _pasteThread;
        private volatile bool _disposed;

        private State _state = State.Idle;
        private int _sessionId;
        private DateTime _startedAt;
        private double _latestRms;
        private string _targetApp = "";

        public event Action OnLogsUpdated;

        public bool IsBusy
        {
            get { return _state != State.Idle; }
        }

        public DictationController(LocalConfig config, CloudCache cache, Control uiDispatcher)
        {
            _config = config;
            _cache = cache;
            _uiDispatcher = uiDispatcher;
            _capsule = new CapsuleForm(delegate(int x, int y)
            {
                _config.capsuleX = x;
                _config.capsuleY = y;
                LocalStore.SaveConfig(_config);
            });

            _maxTimer = new System.Windows.Forms.Timer();
            _maxTimer.Interval = 150;
            _maxTimer.Tick += OnTimerTick;

            _pasteThread = new Thread(RunPasteLoop);
            _pasteThread.IsBackground = true;
            _pasteThread.Start();
        }

        public void AttachWindow(IntPtr hwnd)
        {
            _hotkey = new HotkeyManager(hwnd, _config.hotkey);
            _hotkey.OnHotkeyTriggered += delegate
            {
                _uiDispatcher.BeginInvoke((Action)ToggleDictation);
            };
            _hotkey.OnEscapePressed += delegate
            {
                _uiDispatcher.BeginInvoke((Action)CancelDictation);
            };
        }

        public void ProcessRawInput(IntPtr lParam)
        {
            if (_hotkey != null)
            {
                _hotkey.ProcessRawInput(lParam);
            }
        }

        public void UpdateHotkey(string hotkey)
        {
            if (_hotkey != null)
            {
                _hotkey.SetHotkey(hotkey);
            }
        }

        public void SetHotkeyPaused(bool paused)
        {
            if (_hotkey != null)
            {
                _hotkey.Paused = paused;
            }
        }

        public void UpdateCloudCache(CloudCache cache)
        {
            _cache = cache;
        }

        private string ResolveSingleSource()
        {
            string local = (_config.singleSource ?? "").Trim().ToLowerInvariant();
            if (local == "groq" || local == "google" || local == "mistral")
            {
                return local;
            }
            return "groq";
        }

        private void ToggleDictation()
        {
            if (_state == State.Idle)
            {
                StartDictation();
            }
            else if (_state == State.ListeningSingle)
            {
                FinishSingleDictation();
            }
            else if (_state == State.ListeningRealtime)
            {
                FinishRealtimeDictation();
            }
        }

        private void StartDictation()
        {
            if (_cache == null || _cache.settings == null)
            {
                ShowCapsuleError("尚未同步雲端設定", "error");
                return;
            }

            bool realtime = string.Equals(_config.dictMode, "realtime", StringComparison.OrdinalIgnoreCase);
            if (realtime)
            {
                RealtimeSourceConfig rt = _cache.settings.sources.realtime.google;
                if (rt == null || string.IsNullOrWhiteSpace(rt.endpoint) || string.IsNullOrWhiteSpace(rt.key) || string.IsNullOrWhiteSpace(rt.model))
                {
                    ShowCapsuleError("尚未設定即時轉寫來源", "error");
                    return;
                }
            }
            else
            {
                string active = ResolveSingleSource();
                SingleSourceConfig sc = Providers.GetSingleSource(_cache.settings, active);
                if (sc == null || string.IsNullOrWhiteSpace(sc.endpoint) || string.IsNullOrWhiteSpace(sc.key) || string.IsNullOrWhiteSpace(sc.model))
                {
                    ShowCapsuleError("尚未設定轉寫來源", "error");
                    return;
                }
            }

            _targetApp = PasteInjector.GetForegroundAppName();
            _sessionId++;
            _latestRms = 0;
            _startedAt = DateTime.UtcNow;

            _capture = new AudioCapture();
            _capture.OnChunk += OnAudioChunk;

            try
            {
                if (realtime)
                {
                    _state = State.ListeningRealtime;
                    _capsule.ShowListening(true, _config.capsuleX, _config.capsuleY);
                    StartRealtimeSession();
                }
                else
                {
                    _state = State.ListeningSingle;
                    _capsule.ShowListening(false, _config.capsuleX, _config.capsuleY);
                }

                _capture.Start();
                _maxTimer.Start();
                SoundCue.PlayStart(_config.sound);
            }
            catch (Exception ex)
            {
                CleanupCapture();
                CleanupLive();
                _state = State.Idle;
                ShowCapsuleError("啟動失敗", ex.Message);
            }
        }

        private void OnAudioChunk(byte[] pcmChunk, double rms)
        {
            _latestRms = rms;
            if (_state == State.ListeningRealtime && _liveClient != null)
            {
                _liveClient.SendAudioChunk(pcmChunk);
            }
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            int sec = (int)(DateTime.UtcNow - _startedAt).TotalSeconds;
            _capsule.UpdateTimerAndLevel(sec, _latestRms);

            if (sec >= 60)
            {
                if (_state == State.ListeningSingle)
                {
                    FinishSingleDictation();
                }
                else if (_state == State.ListeningRealtime)
                {
                    FinishRealtimeDictation();
                }
            }
        }

        private void FinishSingleDictation()
        {
            if (_state != State.ListeningSingle) return;
            _state = State.ProcessingSingle;
            _maxTimer.Stop();
            SoundCue.PlayEnd(_config.sound);

            double duration = 0;
            double peakDb = -120.0;
            byte[] pcm = _capture != null ? _capture.Stop(out duration, out peakDb) : new byte[0];
            CleanupCapture();

            if (duration < 1.0 || peakDb < -60.0)
            {
                _capsule.HideCapsule();
                _state = State.Idle;
                return;
            }

            byte[] wav = AudioCapture.WrapPcmAsWav(pcm);
            string active = ResolveSingleSource();
            CloudSettings settings = _cache.settings;
            string writeMethod = _config.writeMethod;
            bool usePolish = _config.usePolish;
            bool useVocab = _config.useVocab;
            string app = _targetApp;
            int sessionId = _sessionId;

            Thread t = new Thread(delegate()
            {
                string err;
                string errDetail;
                double elapsed;
                string text = Providers.TranscribeSingle(settings, active, wav, useVocab, out elapsed, out err, out errDetail);

                if (!string.IsNullOrEmpty(text) && usePolish)
                {
                    text = Providers.PolishText(settings, text);
                }

                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (sessionId != _sessionId) return;
                    _state = State.Idle;
                    if (!string.IsNullOrEmpty(err))
                    {
                        ShowCapsuleError(err, string.IsNullOrEmpty(errDetail) ? err : errDetail);
                        return;
                    }

                    _capsule.HideCapsule();
                    if (string.IsNullOrWhiteSpace(text)) return;

                    LogEntry entry = new LogEntry();
                    entry.type = "transcript";
                    entry.source = active;
                    entry.mode = "single";
                    entry.app = app;
                    entry.duration = Math.Round(duration, 1);
                    entry.elapsed = Math.Round(elapsed, 2);
                    entry.chars = text.Length;
                    entry.summary = string.Format("{0} 單次聽寫完成（{1:F1}s / {2:F1}s）", active, duration, elapsed);
                    entry.detail = text;
                    EnqueuePaste(text, writeMethod, entry);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void StartRealtimeSession()
        {
            _liveClient = new GoogleLiveClient(_cache.settings, _config.useVocab);
            _liveClient.OnInterimText += delegate(string text)
            {
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (_state == State.ListeningRealtime || _state == State.ClosingRealtime)
                    {
                        _capsule.UpdatePreviewText(text);
                    }
                });
            };
            _liveClient.OnFinalText += delegate(string text)
            {
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (string.IsNullOrWhiteSpace(text)) return;

                    LogEntry entry = new LogEntry();
                    entry.type = "transcript";
                    entry.source = "google";
                    entry.mode = "realtime";
                    entry.app = _targetApp;
                    entry.duration = Math.Round((DateTime.UtcNow - _startedAt).TotalSeconds, 1);
                    entry.elapsed = 0;
                    entry.chars = text.Length;
                    entry.summary = "google 即時聽寫句級定稿";
                    entry.detail = text;
                    EnqueuePaste(text, _config.writeMethod, entry);
                });
            };
            _liveClient.OnError += delegate(string err)
            {
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    _maxTimer.Stop();
                    CleanupCapture();
                    CleanupLive();
                    _state = State.Idle;
                    ShowCapsuleError(err, err);
                });
            };
            _liveClient.Start();
        }

        private void FinishRealtimeDictation()
        {
            if (_state != State.ListeningRealtime) return;
            _state = State.ClosingRealtime;
            _maxTimer.Stop();
            SoundCue.PlayEnd(_config.sound);

            double duration;
            double peakDb;
            if (_capture != null)
            {
                _capture.Stop(out duration, out peakDb);
            }
            CleanupCapture();

            GoogleLiveClient client = _liveClient;
            _liveClient = null;

            Thread t = new Thread(delegate()
            {
                if (client != null)
                {
                    client.FinishAndWait();
                    client.Dispose();
                }
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (_state == State.ClosingRealtime)
                    {
                        _capsule.HideCapsule();
                        _state = State.Idle;
                    }
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void CancelDictation()
        {
            if (_state == State.Idle) return;
            _sessionId++;
            _maxTimer.Stop();
            CleanupCapture();
            CleanupLive();
            _capsule.HideCapsule();
            _state = State.Idle;
        }

        private void EnqueuePaste(string text, string writeMethod, LogEntry entry)
        {
            if (_disposed || string.IsNullOrWhiteSpace(text)) return;
            PasteJob job = new PasteJob();
            job.Text = text;
            job.WriteMethod = writeMethod;
            job.Entry = entry;
            _pasteQueue.Enqueue(job);
            try { _pasteSignal.Set(); } catch { }
        }

        private void RunPasteLoop()
        {
            while (!_disposed)
            {
                PasteJob job;
                while (_pasteQueue.TryDequeue(out job))
                {
                    if (_disposed) return;

                    PasteStatus status = PasteInjector.InjectText(job.Text, job.WriteMethod);
                    if (job.Entry != null)
                    {
                        LogStore.Append(job.Entry);
                    }

                    if (!_disposed && _uiDispatcher.IsHandleCreated && !_uiDispatcher.IsDisposed)
                    {
                        PasteStatus capturedStatus = status;
                        string capturedText = job.Text;
                        try
                        {
                            _uiDispatcher.BeginInvoke((Action)delegate
                            {
                                if (capturedStatus != PasteStatus.Success)
                                {
                                    ShowCapsuleError("貼上失敗，文字已留在剪貼簿", capturedText);
                                }
                                else
                                {
                                    NotifyLogsUpdated();
                                }
                            });
                        }
                        catch
                        {
                        }
                    }
                }

                try { _pasteSignal.WaitOne(200); } catch { break; }
            }
        }

        // 清掉記住的位置，下次（或正在顯示的）膠囊回到主螢幕底部置中
        public void ResetCapsulePosition()
        {
            _config.capsuleX = -1;
            _config.capsuleY = -1;
            LocalStore.SaveConfig(_config);
            _capsule.ResetPosition();
        }

        private void ShowCapsuleError(string shortMsg, string detail)
        {
            _capsule.ShowError(shortMsg, _config.capsuleX, _config.capsuleY);
            LogEntry entry = new LogEntry();
            entry.type = "error";
            entry.source = _config.dictMode;
            entry.mode = _config.dictMode;
            entry.app = _targetApp;
            entry.summary = shortMsg;
            entry.detail = detail ?? "";
            LogStore.Append(entry);
            NotifyLogsUpdated();
        }

        private void NotifyLogsUpdated()
        {
            Action handler = OnLogsUpdated;
            if (handler != null) handler();
        }

        private void CleanupCapture()
        {
            if (_capture != null)
            {
                _capture.OnChunk -= OnAudioChunk;
                _capture.Dispose();
                _capture = null;
            }
        }

        private void CleanupLive()
        {
            if (_liveClient != null)
            {
                _liveClient.Dispose();
                _liveClient = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _pasteSignal.Set(); } catch { }
            try { if (_pasteThread != null && _pasteThread.IsAlive) _pasteThread.Join(300); } catch { }
            try { _pasteSignal.Dispose(); } catch { }

            CancelDictation();
            if (_hotkey != null) _hotkey.Dispose();
            if (_maxTimer != null) _maxTimer.Dispose();
            if (_capsule != null) _capsule.Dispose();
        }
    }
}
