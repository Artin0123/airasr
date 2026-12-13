using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AirAsrClient
{
    public sealed class SettingsForm : Form
    {
        private static readonly Color BgColor = Color.FromArgb(15, 17, 21);
        private static readonly Color SurfaceColor = Color.FromArgb(22, 25, 34);
        private static readonly Color Surface2Color = Color.FromArgb(30, 35, 48);
        private static readonly Color BorderColor = Color.FromArgb(43, 50, 66);
        private static readonly Color TextColor = Color.FromArgb(230, 234, 242);
        private static readonly Color MutedColor = Color.FromArgb(149, 160, 181);
        private static readonly Color AccentColor = Color.FromArgb(79, 140, 255);

        private readonly LocalConfig _config;
        private CloudCache _cache;
        private readonly DictationController _controller;

        private TextBox _cloudUrlBox;
        private TextBox _authTokenBox;
        private Button _toggleTokenBtn;
        private Button _syncBtn;
        private Button _openWebBtn;
        private Label _summaryLabel;

        private RadioButton _singleRadio;
        private RadioButton _realtimeRadio;
        private TextBox _hotkeyBox;
        private ComboBox _writeMethodCombo;
        private CheckBox _soundCheck;
        private Button _micTestBtn;

        private Label _statsLabel;
        private TextBox _logsBox;

        private bool _recordingHotkey;
        private readonly HashSet<string> _capturedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _micTesting;

        public SettingsForm(LocalConfig config, CloudCache cache, DictationController controller)
        {
            _config = config;
            _cache = cache;
            _controller = controller;

            Text = "airasr";
            ClientSize = new Size(640, 560);
            MinimumSize = new Size(560, 500);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgColor;
            ForeColor = TextColor;
            Font = new Font("Microsoft YaHei", 10f, FontStyle.Regular, GraphicsUnit.Point);
            ShowInTaskbar = true;

            BuildUi();
            LoadConfigToUi();
            RefreshCloudSummary();
            RefreshLogs();

            _controller.OnLogsUpdated += delegate
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke((Action)RefreshLogs);
                }
            };
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == HotkeyManager.WM_INPUT)
            {
                _controller.ProcessRawInput(m.LParam);
            }
            base.WndProc(ref m);
        }

        private void BuildUi()
        {
            TabControl tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;

            TabPage settingsTab = new TabPage("設定");
            settingsTab.BackColor = BgColor;
            settingsTab.ForeColor = TextColor;
            settingsTab.Padding = new Padding(14);
            settingsTab.AutoScroll = true;

            TabPage logsTab = new TabPage("紀錄");
            logsTab.BackColor = BgColor;
            logsTab.ForeColor = TextColor;
            logsTab.Padding = new Padding(14);

            BuildSettingsTab(settingsTab);
            BuildLogsTab(logsTab);

            tabs.TabPages.Add(settingsTab);
            tabs.TabPages.Add(logsTab);
            Controls.Add(tabs);
        }

        private void BuildSettingsTab(TabPage page)
        {
            int y = 12;
            int labelW = 110;
            int inputX = 128;
            int inputW = 450;

            AddLabel(page, "雲端網址", 14, y + 4, labelW);
            _cloudUrlBox = AddTextBox(page, inputX, y, inputW);
            _cloudUrlBox.Leave += delegate { SaveLocalConfig(); };
            y += 38;

            AddLabel(page, "連線密碼", 14, y + 4, labelW);
            _authTokenBox = AddTextBox(page, inputX, y, inputW - 76);
            _authTokenBox.UseSystemPasswordChar = true;
            _authTokenBox.Leave += delegate { SaveLocalConfig(); };

            _toggleTokenBtn = AddButton(page, "顯示", inputX + inputW - 70, y - 1, 70, 28);
            _toggleTokenBtn.Click += delegate
            {
                _authTokenBox.UseSystemPasswordChar = !_authTokenBox.UseSystemPasswordChar;
                _toggleTokenBtn.Text = _authTokenBox.UseSystemPasswordChar ? "顯示" : "隱藏";
            };
            y += 40;

            _syncBtn = AddButton(page, "立即同步", inputX, y, 110, 32);
            _syncBtn.BackColor = AccentColor;
            _syncBtn.FlatAppearance.BorderColor = AccentColor;
            _syncBtn.Click += delegate { TriggerSync(); };

            _openWebBtn = AddButton(page, "開啟網頁", inputX + 122, y, 110, 32);
            _openWebBtn.Click += delegate
            {
                string url = _cloudUrlBox.Text.Trim();
                if (!string.IsNullOrEmpty(url))
                {
                    try { Process.Start(url); } catch { }
                }
            };
            y += 42;

            _summaryLabel = new Label();
            _summaryLabel.Location = new Point(inputX, y);
            _summaryLabel.Size = new Size(inputW, 44);
            _summaryLabel.ForeColor = MutedColor;
            page.Controls.Add(_summaryLabel);
            y += 54;

            AddLabel(page, "聽寫模式", 14, y + 2, labelW);
            _singleRadio = new RadioButton();
            _singleRadio.Text = "單次聽寫";
            _singleRadio.Location = new Point(inputX, y);
            _singleRadio.AutoSize = true;
            _singleRadio.CheckedChanged += delegate
            {
                if (_singleRadio.Checked) SaveLocalConfig();
            };
            page.Controls.Add(_singleRadio);

            _realtimeRadio = new RadioButton();
            _realtimeRadio.Text = "即時聽寫";
            _realtimeRadio.Location = new Point(inputX + 115, y);
            _realtimeRadio.AutoSize = true;
            _realtimeRadio.CheckedChanged += delegate
            {
                if (_realtimeRadio.Checked) SaveLocalConfig();
            };
            page.Controls.Add(_realtimeRadio);
            y += 38;

            AddLabel(page, "快捷鍵", 14, y + 4, labelW);
            _hotkeyBox = AddTextBox(page, inputX, y, inputW);
            _hotkeyBox.ReadOnly = true;
            _hotkeyBox.Cursor = Cursors.Hand;
            _hotkeyBox.Enter += delegate
            {
                _recordingHotkey = true;
                _capturedKeys.Clear();
                _hotkeyBox.Text = "請按下單鍵或組合鍵（禁止 Esc 與 Win）...";
            };
            _hotkeyBox.Leave += delegate
            {
                _recordingHotkey = false;
                _capturedKeys.Clear();
                _hotkeyBox.Text = _config.hotkey;
            };
            _hotkeyBox.KeyDown += OnHotkeyBoxKeyDown;
            _hotkeyBox.KeyUp += OnHotkeyBoxKeyUp;
            y += 38;

            AddLabel(page, "寫入方式", 14, y + 4, labelW);
            _writeMethodCombo = new ComboBox();
            _writeMethodCombo.Location = new Point(inputX, y);
            _writeMethodCombo.Size = new Size(220, 28);
            _writeMethodCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _writeMethodCombo.BackColor = SurfaceColor;
            _writeMethodCombo.ForeColor = TextColor;
            _writeMethodCombo.Items.AddRange(new object[] { "Ctrl + V", "Ctrl + Shift + V", "Shift + Insert" });
            _writeMethodCombo.SelectedIndexChanged += delegate { SaveLocalConfig(); };
            page.Controls.Add(_writeMethodCombo);
            y += 40;

            AddLabel(page, "聲音提示", 14, y + 2, labelW);
            _soundCheck = new CheckBox();
            _soundCheck.Text = "開啟開始與結束提示音";
            _soundCheck.Location = new Point(inputX, y);
            _soundCheck.AutoSize = true;
            _soundCheck.CheckedChanged += delegate { SaveLocalConfig(); };
            page.Controls.Add(_soundCheck);
            y += 38;

            AddLabel(page, "麥克風測試", 14, y + 4, labelW);
            _micTestBtn = AddButton(page, "測試麥克風（5 秒）", inputX, y, 180, 32);
            _micTestBtn.Click += delegate { RunMicTest(); };
        }

        private void BuildLogsTab(TabPage page)
        {
            _statsLabel = new Label();
            _statsLabel.Dock = DockStyle.Top;
            _statsLabel.Height = 32;
            _statsLabel.ForeColor = MutedColor;
            _statsLabel.TextAlign = ContentAlignment.MiddleLeft;
            page.Controls.Add(_statsLabel);

            _logsBox = new TextBox();
            _logsBox.Dock = DockStyle.Fill;
            _logsBox.Multiline = true;
            _logsBox.ReadOnly = true;
            _logsBox.ScrollBars = ScrollBars.Both;
            _logsBox.WordWrap = false;
            _logsBox.BackColor = SurfaceColor;
            _logsBox.ForeColor = TextColor;
            _logsBox.BorderStyle = BorderStyle.FixedSingle;
            _logsBox.Font = new Font("Consolas", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
            page.Controls.Add(_logsBox);
            _logsBox.BringToFront();
        }

        private Label AddLabel(Control parent, string text, int x, int y, int width)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(width, 24);
            lbl.ForeColor = MutedColor;
            parent.Controls.Add(lbl);
            return lbl;
        }

        private TextBox AddTextBox(Control parent, int x, int y, int width)
        {
            TextBox tb = new TextBox();
            tb.Location = new Point(x, y);
            tb.Size = new Size(width, 28);
            tb.BackColor = SurfaceColor;
            tb.ForeColor = TextColor;
            tb.BorderStyle = BorderStyle.FixedSingle;
            parent.Controls.Add(tb);
            return tb;
        }

        private Button AddButton(Control parent, string text, int x, int y, int width, int height)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Location = new Point(x, y);
            btn.Size = new Size(width, height);
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = Surface2Color;
            btn.ForeColor = TextColor;
            btn.FlatAppearance.BorderColor = BorderColor;
            btn.Cursor = Cursors.Hand;
            parent.Controls.Add(btn);
            return btn;
        }

        private void LoadConfigToUi()
        {
            _cloudUrlBox.Text = _config.cloudUrl ?? "";
            _authTokenBox.Text = _config.authToken ?? "";
            if (string.Equals(_config.dictMode, "realtime", StringComparison.OrdinalIgnoreCase))
            {
                _realtimeRadio.Checked = true;
            }
            else
            {
                _singleRadio.Checked = true;
            }
            _hotkeyBox.Text = string.IsNullOrWhiteSpace(_config.hotkey) ? "Right Ctrl" : _config.hotkey;

            if (string.Equals(_config.writeMethod, "ctrlshiftv", StringComparison.OrdinalIgnoreCase))
            {
                _writeMethodCombo.SelectedIndex = 1;
            }
            else if (string.Equals(_config.writeMethod, "shiftinsert", StringComparison.OrdinalIgnoreCase))
            {
                _writeMethodCombo.SelectedIndex = 2;
            }
            else
            {
                _writeMethodCombo.SelectedIndex = 0;
            }

            _soundCheck.Checked = _config.sound;
        }

        private void SaveLocalConfig()
        {
            _config.cloudUrl = _cloudUrlBox.Text.Trim();
            _config.authToken = _authTokenBox.Text.Trim();
            _config.dictMode = _realtimeRadio.Checked ? "realtime" : "single";
            if (_writeMethodCombo.SelectedIndex == 1) _config.writeMethod = "ctrlshiftv";
            else if (_writeMethodCombo.SelectedIndex == 2) _config.writeMethod = "shiftinsert";
            else _config.writeMethod = "ctrlv";
            _config.sound = _soundCheck.Checked;
            LocalStore.SaveConfig(_config);
            RefreshCloudSummary();
        }

        private void OnHotkeyBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (!_recordingHotkey) return;
            e.SuppressKeyPress = true;
            e.Handled = true;

            int vk = (int)e.KeyCode;
            bool isRight = false;
            if (vk == (int)Keys.RControlKey || vk == (int)Keys.RShiftKey || vk == (int)Keys.RMenu)
            {
                isRight = true;
            }
            string name = HotkeyManager.NormalizeKeyName(vk, isRight);
            if (HotkeyManager.IsForbiddenKey(name)) return;

            _capturedKeys.Add(name);
            _hotkeyBox.Text = string.Join(" + ", _capturedKeys);
        }

        private void OnHotkeyBoxKeyUp(object sender, KeyEventArgs e)
        {
            if (!_recordingHotkey || _capturedKeys.Count == 0) return;
            string combo = string.Join(" + ", _capturedKeys);
            _config.hotkey = combo;
            _controller.UpdateHotkey(combo);
            LocalStore.SaveConfig(_config);
            _recordingHotkey = false;
            _capturedKeys.Clear();
            _hotkeyBox.Text = combo;
            _syncBtn.Focus();
        }

        private void TriggerSync()
        {
            SaveLocalConfig();
            if (string.IsNullOrWhiteSpace(_config.cloudUrl) || string.IsNullOrWhiteSpace(_config.authToken))
            {
                RefreshCloudSummary();
                return;
            }

            _syncBtn.Enabled = false;
            _syncBtn.Text = "同步中...";

            Thread t = new Thread(delegate()
            {
                string err;
                CloudCache updated = CloudClient.SyncSettings(_config.cloudUrl, _config.authToken, out err);
                BeginInvoke((Action)delegate
                {
                    _syncBtn.Enabled = true;
                    _syncBtn.Text = "立即同步";
                    if (updated != null)
                    {
                        _cache = updated;
                        LocalStore.SaveCloudCache(_cache);
                        _controller.UpdateCloudCache(_cache);
                        RefreshCloudSummary();
                    }
                    else
                    {
                        _summaryLabel.Text = "同步失敗：" + (err ?? "連線錯誤");
                    }
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        public void RefreshCloudSummary()
        {
            if (string.IsNullOrWhiteSpace(_config.cloudUrl) || string.IsNullOrWhiteSpace(_config.authToken))
            {
                _summaryLabel.Text = "尚未設定雲端網址或連線密碼，請填寫後點擊「立即同步」。";
                return;
            }

            if (_cache == null || _cache.syncedAt <= 0 || _cache.settings == null)
            {
                _summaryLabel.Text = "尚未同步雲端設定，請點擊「立即同步」。";
                return;
            }

            DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                .AddMilliseconds(_cache.syncedAt)
                .ToLocalTime();

            string singleName = string.IsNullOrEmpty(_cache.settings.activeSingle) ? "未設定" : _cache.settings.activeSingle;
            string polishState = _cache.settings.polish != null && _cache.settings.polish.enabled ? "潤飾開" : "潤飾關";
            string vocabState = _cache.settings.vocab != null && _cache.settings.vocab.enabled ? "詞彙開" : "詞彙關";

            _summaryLabel.Text = string.Format(
                "最後同步：{0:yyyy-MM-dd HH:mm:ss}\n單次：{1} | 即時：google | {2} | {3}",
                dt,
                singleName,
                polishState,
                vocabState);
        }

        private void RunMicTest()
        {
            if (_micTesting || _controller.IsBusy) return;
            _micTesting = true;
            _micTestBtn.Enabled = false;
            _micTestBtn.Text = "錄音中...";

            Thread t = new Thread(delegate()
            {
                AudioCapture cap = new AudioCapture();
                try
                {
                    cap.Start();
                    Thread.Sleep(5000);
                    double dur;
                    double peak;
                    byte[] pcm = cap.Stop(out dur, out peak);
                    byte[] wav = AudioCapture.WrapPcmAsWav(pcm);

                    BeginInvoke((Action)delegate { _micTestBtn.Text = "回放中..."; });
                    AudioCapture.PlayWavSync(wav);
                }
                catch
                {
                }
                finally
                {
                    cap.Dispose();
                    _micTesting = false;
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((Action)delegate
                        {
                            _micTestBtn.Text = "測試麥克風（5 秒）";
                            _micTestBtn.Enabled = true;
                        });
                    }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public void RefreshLogs()
        {
            List<LogEntry> entries = LogStore.LoadAndPrune();
            LogStats stats = LogStore.ComputeStats(entries);

            _statsLabel.Text = string.Format(
                "最近 7 天：累計字數 {0} | 累計時間 {1:F1}s | 累計次數 {2}",
                stats.chars,
                stats.duration,
                stats.count);

            StringBuilder sb = new StringBuilder();
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                LogEntry e = entries[i];
                DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    .AddMilliseconds(e.timestamp)
                    .ToLocalTime();

                sb.AppendLine(string.Format("[{0:MM-dd HH:mm:ss}] [{1}] {2}", dt, e.app, e.summary));
                if (!string.IsNullOrEmpty(e.detail))
                {
                    sb.AppendLine("  " + e.detail);
                }
            }
            _logsBox.Text = sb.ToString();
        }
    }
}
