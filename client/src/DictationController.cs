using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AirAsrClient
{
    public sealed class DictationController : IDisposable
    {
        // 試錄長度，與網頁版麥克風測試相同（同樣多錄 AudioCapture.TailMs）
        public const int TestSeconds = 5;

        // 取得目前處理中訊息的發生時間（與 Environment.TickCount 同一個時鐘）
        [DllImport("user32.dll")]
        private static extern int GetMessageTime();

        private enum State
        {
            Idle,
            ListeningSingle,
            ProcessingSingle,
            ListeningRealtime,
            ClosingRealtime,
            TestRecording,   // 試錄：用膠囊顯示計時與音量
            TestPlayback     // 試錄回放：計時跟著播放位置，音量條顯示錄到的聲音
        }

        private sealed class PasteJob
        {
            public string Text;
            public string WriteMethod;
            public string App;
            public bool ExcludeFromHistory; // 即時模式的一句：不進剪貼簿歷程記錄
            public bool KeepOnly;       // 即時模式整次結束：只把全文留給剪貼簿歷程記錄，不貼上
        }

        // 一段要送去單次轉寫的錄音，只放在記憶體、不寫硬碟。
        // 送出失敗（任何原因）或傳送中按 Esc 時一律保留，直到送出成功或使用者點膠囊放棄：
        // 按快捷鍵（與開始聽寫同一個觸發）重送。等待時膠囊不會自動消失，也不設時限：
        // 時限一到錄音就消失，等於替使用者決定放棄，而且會讓「下一次按快捷鍵」是重送還是新錄音變得看不出來
        private sealed class Recording
        {
            public byte[] Wav;
            public double Duration;
            public string Source;

            public static Recording FromPcm(byte[] pcm, double duration, string source)
            {
                Recording rec = new Recording();
                rec.Wav = AudioCapture.WrapPcmAsWav(pcm);
                rec.Duration = duration;
                rec.Source = source;
                return rec;
            }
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

        private volatile State _state = State.Idle;
        private int _sessionId;
        private DateTime _startedAt;
        private double _latestRms;
        private string _targetApp = "";
        private long _session;              // 這次聽寫的編號，寫進每筆紀錄，統計時同一次只算一次
        private int _settledAt;             // 最近一次「背景工作結束、畫面跟著改變」的時間（TickCount）
        private DictError _deferredError;   // 忙碌中發生、等回到待機才顯示的錯誤（例如即時模式某一句貼上失敗）

        // 即時模式
        private DateTime _lastFinalAt;      // 上一句定稿的時間，每句只記與上一句之間的時長
        private bool _realtimeGotText;      // 這次是否已經輸出過文字
        private string _realtimeCloseError; // 結束等待期間收到的錯誤，等收尾時一併處理
        private string _pendingInterim = ""; // 目前這一句還沒定稿的預覽文字
        private string _realtimeText = "";  // 這次已經輸出的全文，整次結束時留一份給剪貼簿歷程記錄
        private Recording _closing;         // 收尾中、可能要改用單次的整段錄音
        private GoogleLiveClient _closingClient; // 收尾中的連線，按 Esc 時直接中斷

        // 單次送出與重送
        private Recording _processing;      // 正在送出的錄音
        private CancellationTokenSource _processingCancel; // 按 Esc 時中斷送出中的連線
        private Recording _pendingResend;   // 等待使用者決定重送或放棄的錄音
        private string _pendingCapsuleText; // 等待重送膠囊的文字
        private bool _showingPending;       // 膠囊目前顯示的是等待重送的提示（只有這時點膠囊才算放棄）

        // 試錄
        private Action _testDone;           // 試錄結束（含取消、失敗）時通知設定視窗
        private SoundPlayer _testPlayer;
        private readonly List<double> _testLevels = new List<double>(); // 錄音時每段的音量，回放時照順序顯示
        private int _testId;

        public event Action OnLogsUpdated;

        public DictationController(LocalConfig config, CloudCache cache, Control uiDispatcher)
        {
            _config = config;
            _cache = cache;
            _uiDispatcher = uiDispatcher;
            _settledAt = Environment.TickCount;
            _capsule = new CapsuleForm(delegate(double x, double y)
            {
                _config.capsuleRelX = x;
                _config.capsuleRelY = y;
                LocalStore.SaveConfig(_config);
            });
            _capsule.Clicked += OnCapsuleClicked;
            _capsule.ErrorExpired += OnCapsuleErrorExpired;

            _maxTimer = new System.Windows.Forms.Timer();
            _maxTimer.Interval = 100;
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
                // 觸發是在處理 WM_INPUT 時同步發生的，所以這裡拿到的是按鍵（單獨修飾鍵則是放開）實際發生的時間
                int pressedAt = GetMessageTime();
                _uiDispatcher.BeginInvoke((Action)delegate { ToggleDictation(pressedAt); });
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
            return Providers.NormalizeSingleSource(_config.singleSource);
        }

        private bool SingleSourceReady()
        {
            return _cache != null && Providers.IsSingleSourceReady(_cache.settings, ResolveSingleSource());
        }

        // 背景工作（轉寫結果、即時收尾、即時斷線）讓畫面改變時呼叫
        private void MarkSettled()
        {
            _settledAt = Environment.TickCount;
        }

        // 按鍵發生在畫面改變之前就不算：例如處理中多按了一下，結果剛好在這一下被處理前回來，
        // 這一下是對「處理中」按的（當時按了沒有作用），不能變成重送或開始新的錄音
        internal static bool IsStalePress(int pressedAt, int settledAt)
        {
            return unchecked(pressedAt - settledAt) < 0;
        }

        private void ToggleDictation(int pressedAt)
        {
            if (IsStalePress(pressedAt, _settledAt)) return;

            if (_state == State.Idle)
            {
                if (_pendingResend != null)
                {
                    ResendPending();
                    return;
                }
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
            // ProcessingSingle、ClosingRealtime：等結果回來，按了沒有作用；試錄中也不理會（Esc 可中止試錄）
        }

        private void StartDictation()
        {
            // 先抓前景程式，連開始前的檢查錯誤也記得是在哪裡按的，不會沿用上一次的程式名稱
            _targetApp = PasteInjector.GetForegroundAppName();
            _deferredError = null;

            if (_cache == null || _cache.settings == null)
            {
                ShowError(DictError.NotSynced(), _targetApp);
                return;
            }

            bool realtime = string.Equals(_config.dictMode, "realtime", StringComparison.OrdinalIgnoreCase);
            if (realtime && !Providers.IsRealtimeSourceReady(_cache.settings))
            {
                ShowError(DictError.NoRealtimeSource(), _targetApp);
                return;
            }
            if (!realtime && !SingleSourceReady())
            {
                ShowError(DictError.NoSource(), _targetApp);
                return;
            }

            _sessionId++;
            _session = LogStore.NowMs();
            _latestRms = 0;

            _capture = new AudioCapture();
            _capture.OnChunk += OnAudioChunk;

            try
            {
                if (realtime)
                {
                    _state = State.ListeningRealtime;
                    _capsule.ShowListening(true, _config.capsuleRelX, _config.capsuleRelY);
                    // 先開始連線；連線就緒前收到的音訊會排隊，所以一開始講的話不會漏掉
                    StartRealtimeSession();
                }
                else
                {
                    _state = State.ListeningSingle;
                    _capsule.ShowListening(false, _config.capsuleRelX, _config.capsuleRelY);
                }

                _capture.Start();
                // 麥克風真正開始收音後才開始計時（與網頁版相同），開啟裝置花的時間不算進 60 秒
                _startedAt = DateTime.UtcNow;
                _lastFinalAt = _startedAt;
                _maxTimer.Start();
                SoundCue.PlayStart(_config.sound);
            }
            catch (Exception ex)
            {
                _maxTimer.Stop();
                CleanupCapture();
                CleanupLive();
                _state = State.Idle;
                ShowError(DictError.MicFailed(ex.Message), _targetApp);
            }
        }

        // 在錄音執行緒上呼叫
        private void OnAudioChunk(byte[] pcmChunk, double rms)
        {
            _latestRms = rms;
            State state = _state;
            if (state == State.TestRecording)
            {
                lock (_testLevels) _testLevels.Add(rms);
                return;
            }
            GoogleLiveClient live = _liveClient;
            if (state == State.ListeningRealtime && live != null)
            {
                live.SendAudioChunk(pcmChunk);
            }
        }

        // 試錄：和聽寫用同一個膠囊，錄 5 秒（多錄 0.5 秒讓計時停在 0:05）後立刻回放。
        // 不呼叫轉寫、不寫硬碟、不播提示音（提示音會被錄進去）。回傳 true 表示試錄進行中、之後會呼叫 onDone
        public bool StartCapsuleTest(Action onDone)
        {
            if (_state != State.Idle || _disposed) return false;

            _testId++;
            _testDone = onDone;
            _latestRms = 0;
            _showingPending = false;
            lock (_testLevels) _testLevels.Clear();
            _capture = new AudioCapture();
            _capture.OnChunk += OnAudioChunk;
            try
            {
                _state = State.TestRecording;
                _capsule.ShowListening(false, _config.capsuleRelX, _config.capsuleRelY);
                _capture.Start();
                _startedAt = DateTime.UtcNow;
                _maxTimer.Start();
                return true;
            }
            catch (Exception ex)
            {
                CleanupCapture();
                EndCapsuleTest(false);
                ShowError(DictError.MicFailed(ex.Message), "");
                // 已經同步結束（onDone 也已呼叫），呼叫端不用停用按鈕
                return false;
            }
        }

        private void TickCapsuleTest(double elapsedMs)
        {
            int shown = Math.Min((int)(elapsedMs / 1000), TestSeconds);
            if (_state == State.TestRecording)
            {
                _capsule.UpdateTimerAndLevel(shown, _latestRms);
                if (elapsedMs >= TestSeconds * 1000 + AudioCapture.TailMs) BeginTestPlayback();
                return;
            }

            double level = 0;
            int idx = (int)(elapsedMs / AudioCapture.ChunkMs);
            lock (_testLevels)
            {
                if (idx >= 0 && idx < _testLevels.Count) level = _testLevels[idx];
            }
            _capsule.UpdateTimerAndLevel(shown, level);
        }

        private void BeginTestPlayback()
        {
            double duration;
            double peakDb;
            byte[] pcm = _capture != null ? _capture.Stop(out duration, out peakDb) : new byte[0];
            CleanupCapture();

            SoundPlayer player = new SoundPlayer(new MemoryStream(AudioCapture.WrapPcmAsWav(pcm)));
            _testPlayer = player;
            _state = State.TestPlayback;
            _capsule.ShowListening(false, _config.capsuleRelX, _config.capsuleRelY);
            _startedAt = DateTime.UtcNow;
            int testId = _testId;

            Thread t = new Thread(delegate()
            {
                try { player.PlaySync(); } catch { }
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (testId != _testId || _state != State.TestPlayback) return;
                    EndCapsuleTest(true);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        // 試錄結束（播完、按 Esc、麥克風打不開）：收起膠囊；如果原本有錄音在等待重送，把那個膠囊放回去
        private void EndCapsuleTest(bool hide)
        {
            _testId++;
            _maxTimer.Stop();
            CleanupCapture();
            if (_testPlayer != null)
            {
                try { _testPlayer.Stop(); } catch { }
                try { _testPlayer.Stream.Dispose(); } catch { }
                _testPlayer = null;
            }
            lock (_testLevels) _testLevels.Clear();
            _state = State.Idle;

            if (_pendingResend != null) ShowPendingCapsule(_pendingCapsuleText);
            else if (hide) HideOrShowDeferred();

            Action done = _testDone;
            _testDone = null;
            if (done != null) done();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            double elapsedMs = (DateTime.UtcNow - _startedAt).TotalMilliseconds;
            if (_state == State.TestRecording || _state == State.TestPlayback)
            {
                TickCapsuleTest(elapsedMs);
                return;
            }
            int shown = Math.Min((int)(elapsedMs / 1000), AudioCapture.MaxRecordSeconds);
            _capsule.UpdateTimerAndLevel(shown, _latestRms);

            if (elapsedMs >= AudioCapture.MaxRecordSeconds * 1000 + AudioCapture.TailMs)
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

        private static bool HasSpeech(double duration, double peakDb)
        {
            return duration >= 1.0 && peakDb >= -60.0;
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

            if (!HasSpeech(duration, peakDb))
            {
                _state = State.Idle;
                HideOrShowDeferred();
                return;
            }

            _capsule.ShowProcessing();
            RunSingleTranscription(Recording.FromPcm(pcm, duration, ResolveSingleSource()), false);
        }

        // 重送保留的錄音，結果貼到現在的前景程式。錄音在送出成功前都還算保留中，失敗會再回到等待重送。
        // 當時的轉寫來源若已經不能用（例如同步後被清掉），改用目前選的單次來源
        private void ResendPending()
        {
            Recording rec = _pendingResend;
            _pendingResend = null;
            _showingPending = false;
            if (_cache == null || !Providers.IsSingleSourceReady(_cache.settings, rec.Source))
            {
                rec.Source = ResolveSingleSource();
            }

            _targetApp = PasteInjector.GetForegroundAppName();
            _deferredError = null;
            _sessionId++;
            _session = LogStore.NowMs();
            _state = State.ProcessingSingle;
            ShowSingleProcessing();
            RunSingleTranscription(rec, true);
        }

        // 從等待重送或即時收尾轉成單次送出：換成單次版型並顯示「處理中」
        private void ShowSingleProcessing()
        {
            _capsule.ShowListening(false, _config.capsuleRelX, _config.capsuleRelY);
            _capsule.ShowProcessing();
        }

        private void RunSingleTranscription(Recording rec, bool resent)
        {
            CloudSettings settings = _cache != null ? _cache.settings : null;
            string writeMethod = _config.writeMethod;
            bool usePolish = _config.usePolish;
            bool useVocab = _config.useVocab;
            string app = _targetApp;
            int sessionId = _sessionId;
            long session = _session;
            _processing = rec;
            CancellationTokenSource cts = new CancellationTokenSource();
            _processingCancel = cts;

            Thread t = new Thread(delegate()
            {
                DictError err;
                double elapsed;
                string text = Providers.TranscribeSingle(settings, rec.Source, rec.Wav, useVocab, cts.Token, out elapsed, out err);

                if (err == null && !string.IsNullOrEmpty(text) && usePolish)
                {
                    text = Providers.PolishText(settings, text, cts.Token);
                }
                // cts 不在這裡 Dispose：UI 執行緒可能同時按 Esc 呼叫 Cancel，沒有計時器的 CTS 交給 GC 即可

                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    // 已經被 Esc 取消（錄音已轉成等待重送）或程式正在關閉：結果不用了
                    if (sessionId != _sessionId || _disposed) return;
                    _processing = null;
                    _processingCancel = null;
                    _state = State.Idle;
                    MarkSettled();
                    if (err != null)
                    {
                        // 不管什麼原因失敗都保留錄音；重送次數不設上限，每一次都是使用者自己按的
                        _pendingResend = rec;
                        ShowError(err, app);
                        return;
                    }

                    HideOrShowDeferred();
                    if (string.IsNullOrWhiteSpace(text)) return;

                    LogEntry entry = new LogEntry();
                    entry.type = "transcript";
                    entry.source = rec.Source;
                    entry.mode = "single";
                    entry.app = app;
                    entry.session = session;
                    entry.resent = resent;
                    entry.duration = Math.Round(rec.Duration, 1);
                    entry.elapsed = Math.Round(elapsed, 2);
                    entry.chars = text.Length;
                    entry.summary = string.Format("{0} 單次聽寫完成", rec.Source);
                    entry.detail = text;
                    EnqueuePaste(text, writeMethod, entry, false);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void StartRealtimeSession()
        {
            _realtimeGotText = false;
            _realtimeText = "";
            _realtimeCloseError = null;
            _pendingInterim = "";

            GoogleLiveClient client = new GoogleLiveClient(_cache.settings, _config.useVocab);
            _liveClient = client;
            int sessionId = _sessionId;
            client.OnInterimText += delegate(string text)
            {
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (sessionId != _sessionId) return;
                    if (_state == State.ListeningRealtime || _state == State.ClosingRealtime)
                    {
                        _pendingInterim = text ?? "";
                        _capsule.UpdatePreviewText(text);
                    }
                });
            };
            client.OnFinalText += delegate(string text)
            {
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    // 按 Esc 取消後才到的定稿不貼上
                    if (sessionId != _sessionId || string.IsNullOrWhiteSpace(text)) return;
                    // 這一句的預覽已經由定稿取代
                    _pendingInterim = "";
                    EmitRealtimeText(text, "google 即時聽寫句級定稿");
                });
            };
            client.OnError += delegate(string err)
            {
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (sessionId != _sessionId) return;

                    // 已經按了結束：錄音還在收尾的執行緒手上，交給收尾一起判斷要不要改用單次
                    if (_state == State.ClosingRealtime)
                    {
                        _realtimeCloseError = err;
                        return;
                    }
                    if (_state != State.ListeningRealtime || _liveClient != client) return;

                    // 連預覽都還沒收到就斷線：繼續錄音，這次改用單次轉寫，講完照常按快捷鍵結束
                    bool received = _realtimeGotText || !string.IsNullOrWhiteSpace(_pendingInterim);
                    if (!received && SingleSourceReady())
                    {
                        CleanupLive();
                        _state = State.ListeningSingle;
                        _capsule.ShowListening(false, _config.capsuleRelX, _config.capsuleRelY);
                        AppendInfo("即時連線失敗，這次改用單次轉寫", err, _targetApp);
                        return;
                    }

                    // 已經收到東西：斷線當下的預覽文字直接貼上，然後結束
                    FlushPendingInterim();
                    KeepRealtimeText();
                    _maxTimer.Stop();
                    CleanupCapture();
                    CleanupLive();
                    _state = State.Idle;
                    MarkSettled();
                    ShowError(DictError.Realtime(err), _targetApp);
                });
            };
            client.Start();
        }

        // 即時模式貼上一段文字並寫紀錄
        private void EmitRealtimeText(string text, string summary)
        {
            _realtimeGotText = true;

            // 每句只記和上一句之間的時長，同一次的各句加起來才等於這次講了多久
            DateTime now = DateTime.UtcNow;
            double sinceLast = (now - _lastFinalAt).TotalSeconds;
            _lastFinalAt = now;

            LogEntry entry = new LogEntry();
            entry.type = "transcript";
            entry.source = "google";
            entry.mode = "realtime";
            entry.app = _targetApp;
            entry.session = _session;
            entry.duration = Math.Round(Math.Max(0, sinceLast), 1);
            entry.elapsed = 0;
            entry.chars = text.Length;
            entry.summary = summary;
            entry.detail = text;
            // 每句都進剪貼簿歷程記錄的話一次會多好幾筆，所以每句都排除，整次結束時再留一份全文
            _realtimeText += text;
            EnqueuePaste(text, _config.writeMethod, entry, true);
        }

        // 即時模式整次結束（正常結束、斷線、Esc）：排在最後一句後面，把這次的全文留給剪貼簿歷程記錄
        private void KeepRealtimeText()
        {
            string text = _realtimeText;
            _realtimeText = "";
            if (_disposed || string.IsNullOrEmpty(text)) return;
            PasteJob job = new PasteJob();
            job.Text = text;
            job.KeepOnly = true;
            QueuePaste(job);
        }

        // 斷線或收尾時還有沒等到定稿的預覽文字：收到什麼就貼什麼，不讓最後一句消失
        private void FlushPendingInterim()
        {
            string text = _pendingInterim;
            _pendingInterim = "";
            if (string.IsNullOrWhiteSpace(text)) return;
            EmitRealtimeText(text, "google 即時聽寫預覽文字（未定稿）");
        }

        private void FinishRealtimeDictation()
        {
            if (_state != State.ListeningRealtime) return;
            _state = State.ClosingRealtime;
            _maxTimer.Stop();
            SoundCue.PlayEnd(_config.sound);

            double duration = 0;
            double peakDb = -120.0;
            byte[] pcm = _capture != null ? _capture.Stop(out duration, out peakDb) : new byte[0];
            CleanupCapture();
            // 收尾等最後幾句定稿：上方計時格改成「處理中」，下方預覽照常更新
            _capsule.ShowProcessing();

            GoogleLiveClient client = _liveClient;
            _liveClient = null;
            _closingClient = client;
            int sessionId = _sessionId;

            // 收尾期間若一句都沒收到，這段錄音是唯一的備份：收尾結束時可能改用單次，收尾中按 Esc 也能留著重送
            Recording closing = HasSpeech(duration, peakDb)
                ? Recording.FromPcm(pcm, duration, ResolveSingleSource())
                : null;
            _closing = closing;

            Thread t = new Thread(delegate()
            {
                if (client != null)
                {
                    client.FinishAndWait();
                    client.Dispose();
                }
                _uiDispatcher.BeginInvoke((Action)delegate
                {
                    if (sessionId != _sessionId || _state != State.ClosingRealtime || _disposed) return;
                    _closing = null;
                    _closingClient = null;
                    MarkSettled();
                    // 收尾結束還有沒等到定稿的預覽（收尾逾時或斷線）：照樣貼上
                    FlushPendingInterim();
                    KeepRealtimeText();

                    // 有講話卻一句結果都沒收到（例如還沒連上就按了結束，或收尾時斷線）：
                    // 整段錄音改用單次轉寫，不讓這段話靜靜消失
                    if (!_realtimeGotText && closing != null)
                    {
                        string reason = string.IsNullOrEmpty(_realtimeCloseError)
                            ? "結束時還沒有收到任何即時轉寫結果"
                            : _realtimeCloseError;
                        if (SingleSourceReady())
                        {
                            AppendInfo("即時模式沒有收到結果，這次改用單次轉寫", reason, _targetApp);
                            _state = State.ProcessingSingle;
                            ShowSingleProcessing();
                            RunSingleTranscription(closing, false);
                            return;
                        }
                        _state = State.Idle;
                        ShowError(DictError.Realtime(reason), _targetApp);
                        return;
                    }

                    _state = State.Idle;
                    if (!string.IsNullOrEmpty(_realtimeCloseError))
                    {
                        // 已經輸出過文字，但收尾時斷線：最後一段可能沒收到，讓使用者知道
                        ShowError(DictError.Realtime(_realtimeCloseError), _targetApp);
                        return;
                    }
                    HideOrShowDeferred();
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        // 等待重送時點膠囊：放棄這段錄音並收起膠囊。膠囊顯示的是其他訊息、或不在待機時，點了沒有作用（拖曳照常）
        private void OnCapsuleClicked()
        {
            if (_state != State.Idle || _pendingResend == null || !_showingPending) return;
            _pendingResend = null;
            _showingPending = false;
            HideOrShowDeferred();
        }

        // 有錄音在等待時，暫時顯示的錯誤（例如重送失敗的原因、前一段貼上失敗）時間到後，換回等待重送的膠囊
        private void OnCapsuleErrorExpired()
        {
            if (_state == State.Idle && _pendingResend != null && !_showingPending)
            {
                ShowPendingCapsule(_pendingCapsuleText);
            }
        }

        // Esc：錄音中是放棄這次聽寫；傳送中或即時收尾中是不等了，在本機中斷連線，但錄音留著可以重送
        // （Esc 全域偵測，在別的程式按到也不會丟掉講過的話）。等待重送時不理會 Esc，放棄改由點膠囊
        private void CancelDictation()
        {
            if (_state == State.Idle) return;

            if (_state == State.TestRecording || _state == State.TestPlayback)
            {
                EndCapsuleTest(true);
                return;
            }

            if (_processingCancel != null)
            {
                _processingCancel.Cancel();
                _processingCancel = null;
            }
            if (_closingClient != null)
            {
                // Dispose 會等收發執行緒結束一小段時間，放到背景做，不卡 UI
                GoogleLiveClient c = _closingClient;
                _closingClient = null;
                ThreadPool.QueueUserWorkItem(delegate { c.Dispose(); });
            }

            // 即時模式中途按 Esc：已經貼出去的句子照樣留一份全文給剪貼簿歷程記錄
            if (_state == State.ListeningRealtime || _state == State.ClosingRealtime) KeepRealtimeText();

            Recording keep = null;
            if (_state == State.ProcessingSingle) keep = _processing;
            // 即時收尾中還沒輸出任何文字：和傳送中一樣，錄音留著，可改用單次重送
            else if (_state == State.ClosingRealtime && !_realtimeGotText) keep = _closing;

            _sessionId++;
            _processing = null;
            _closing = null;
            _maxTimer.Stop();
            CleanupCapture();
            CleanupLive();
            _state = State.Idle;

            if (keep != null && !_disposed)
            {
                _pendingResend = keep;
                ShowError(DictError.Cancelled(), _targetApp);
                return;
            }
            _capsule.HideCapsule();
        }

        // 轉寫結果在這裡（UI 執行緒）就寫進紀錄，順序與錯誤紀錄一致；就算貼上卡住或失敗，紀錄裡也已經有文字
        private void EnqueuePaste(string text, string writeMethod, LogEntry entry, bool excludeFromHistory)
        {
            if (_disposed || string.IsNullOrWhiteSpace(text)) return;
            LogStore.Append(entry);
            NotifyLogsUpdated();

            PasteJob job = new PasteJob();
            job.Text = text;
            job.WriteMethod = writeMethod;
            job.App = entry.app;
            job.ExcludeFromHistory = excludeFromHistory;
            QueuePaste(job);
        }

        // 交給背景貼上執行緒，依排入的順序處理
        private void QueuePaste(PasteJob job)
        {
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

                    if (job.KeepOnly)
                    {
                        PasteInjector.KeepForHistory(job.Text);
                        continue;
                    }
                    PasteStatus status = PasteInjector.InjectText(job.Text, job.WriteMethod, job.ExcludeFromHistory);
                    if (status == PasteStatus.Success || _disposed) continue;
                    if (!_uiDispatcher.IsHandleCreated || _uiDispatcher.IsDisposed) continue;

                    string app = job.App;
                    try
                    {
                        if (status == PasteStatus.RestoreFailed)
                        {
                            // 已經貼上，不打斷畫面，只寫紀錄
                            _uiDispatcher.BeginInvoke((Action)delegate
                            {
                                AppendInfo("剪貼簿沒有還原", "剪貼簿被其他程式占用超過 1 秒，現在是轉寫文字，原本的內容沒有放回去", app);
                            });
                            continue;
                        }
                        // 文字已經在轉寫紀錄裡，這裡只記一筆貼上失敗
                        DictError err = DictError.FromPaste(status);
                        _uiDispatcher.BeginInvoke((Action)delegate { ShowError(err, app); });
                    }
                    catch
                    {
                    }
                }

                try { _pasteSignal.WaitOne(200); } catch { break; }
            }
        }

        // 清掉記住的位置，下次（或正在顯示的）膠囊回到所在螢幕的底部置中
        public void ResetCapsulePosition()
        {
            _config.capsuleRelX = -1;
            _config.capsuleRelY = -1;
            LocalStore.SaveConfig(_config);
            _capsule.ResetPosition();
        }

        // 寫紀錄並顯示錯誤。膠囊只顯示固定短句；紀錄寫同一句（不含「按快捷鍵重送」這類當下提示），有額外資訊才另寫細節。
        // - 忙碌中（錄音、處理中、試錄）：不打斷畫面，等回到待機再顯示
        // - 有錄音保留中：暫時性錯誤直接停在等待重送的膠囊；其他錯誤先顯示原因 5 秒，再換回等待重送的膠囊
        private void ShowError(DictError err, string app)
        {
            LogEntry entry = new LogEntry();
            entry.type = "error";
            entry.mode = _config.dictMode;
            entry.app = app ?? "";
            entry.session = _session;
            entry.summary = err.Message;
            entry.detail = err.Detail;
            LogStore.Append(entry);
            NotifyLogsUpdated();

            if (_state != State.Idle)
            {
                _deferredError = err;
                return;
            }

            if (_pendingResend != null)
            {
                if (err.Retryable)
                {
                    ShowPendingCapsule(err.CapsuleText);
                    return;
                }
                _pendingCapsuleText = DictError.KeptCapsuleText;
            }
            _showingPending = false;
            _capsule.ShowError(err.CapsuleText, _config.capsuleRelX, _config.capsuleRelY);
        }

        private void ShowPendingCapsule(string text)
        {
            _pendingCapsuleText = string.IsNullOrEmpty(text) ? DictError.KeptCapsuleText : text;
            _showingPending = true;
            _capsule.ShowError(_pendingCapsuleText, _config.capsuleRelX, _config.capsuleRelY, 0);
        }

        // 回到待機、本來要收起膠囊時：忙碌中有延後的錯誤就顯示出來，否則收起
        private void HideOrShowDeferred()
        {
            DictError deferred = _deferredError;
            _deferredError = null;
            if (deferred != null)
            {
                _showingPending = false;
                _capsule.ShowError(deferred.CapsuleText, _config.capsuleRelX, _config.capsuleRelY);
                return;
            }
            _capsule.HideCapsule();
        }

        private void AppendInfo(string summary, string detail, string app)
        {
            LogEntry entry = new LogEntry();
            entry.mode = _config.dictMode;
            entry.app = app ?? "";
            entry.session = _session;
            entry.summary = summary;
            entry.detail = (detail ?? "").Trim();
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
