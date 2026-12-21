using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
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
        private static readonly Color DangerColor = Color.FromArgb(239, 83, 80);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        private readonly LocalConfig _config;
        private CloudCache _cache;
        private readonly DictationController _controller;
        private readonly float _dpiScale;

        private Button _tabSettingsBtn;
        private Button _tabLogsBtn;
        private Panel _settingsPage;
        private Panel _logsPage;

        private TextBox _cloudUrlBox;
        private TextBox _authTokenBox;
        private Button _toggleTokenBtn;
        private Button _syncBtn;
        private Button _openWebBtn;
        private Label _summaryLabel;

        private RadioButton _singleRadio;
        private RadioButton _realtimeRadio;
        private ComboBox _singleSourceCombo;
        private TextBox _hotkeyBox;
        private ComboBox _writeMethodCombo;
        private CheckBox _polishCheck;
        private CheckBox _vocabCheck;
        private CheckBox _soundCheck;
        private Button _micTestBtn;

        private Label _statsLabel;
        private TextBox _logsBox;

        private bool _loadingUi;
        private bool _recordingHotkey;
        private readonly HashSet<string> _capturedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _micTesting;

        public SettingsForm(LocalConfig config, CloudCache cache, DictationController controller)
        {
            _config = config;
            _cache = cache;
            _controller = controller;

            using (Graphics g = CreateGraphics())
            {
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
            }

            Text = "airasr";
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgColor;
            ForeColor = TextColor;
            Font = new Font("Microsoft YaHei", 11f, FontStyle.Regular, GraphicsUnit.Point);
            ClientSize = new Size(S(600), S(480));
            MinimumSize = new Size(S(520), S(440));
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDarkTitleBar(Handle);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyDarkTitleBar(Handle);
            ApplyDarkScrollBar(_settingsPage.Handle);
            ApplyDarkScrollBar(_logsBox.Handle);
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private static void ApplyDarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int dark = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
                }
                int black = 0x00000000;
                DwmSetWindowAttribute(hwnd, 34, ref black, sizeof(int)); // DWMWA_BORDER_COLOR
                DwmSetWindowAttribute(hwnd, 35, ref black, sizeof(int)); // DWMWA_CAPTION_COLOR
            }
            catch { }
        }

        private static void ApplyDarkScrollBar(IntPtr hwnd)
        {
            try { SetWindowTheme(hwnd, "DarkMode_Explorer", null); } catch { }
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
            // 頁籤下方 1px 分隔線
            Panel tabBorder = new Panel();
            tabBorder.Dock = DockStyle.Top;
            tabBorder.Height = 1;
            tabBorder.BackColor = BorderColor;

            // 頂部平鋪雙頁籤
            FlowLayoutPanel tabBar = new FlowLayoutPanel();
            tabBar.Dock = DockStyle.Top;
            tabBar.AutoSize = true;
            tabBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            tabBar.WrapContents = false;
            tabBar.BackColor = SurfaceColor;
            tabBar.Padding = new Padding(S(8), 0, S(8), 0);
            tabBar.Margin = Padding.Empty;

            _tabSettingsBtn = MakeTabButton("設定");
            _tabSettingsBtn.Click += delegate { SwitchTab(true); };
            _tabLogsBtn = MakeTabButton("紀錄");
            _tabLogsBtn.Click += delegate { SwitchTab(false); };

            tabBar.Controls.Add(_tabSettingsBtn);
            tabBar.Controls.Add(_tabLogsBtn);

            _settingsPage = new Panel();
            _settingsPage.Dock = DockStyle.Fill;
            _settingsPage.BackColor = BgColor;
            _settingsPage.AutoScroll = true;
            BuildSettingsPage(_settingsPage);

            _logsPage = new Panel();
            _logsPage.Dock = DockStyle.Fill;
            _logsPage.BackColor = BgColor;
            _logsPage.Padding = new Padding(S(18), S(14), S(18), S(18));
            _logsPage.Visible = false;
            BuildLogsPage(_logsPage);

            Controls.Add(_settingsPage);
            Controls.Add(_logsPage);
            Controls.Add(tabBorder);
            Controls.Add(tabBar);
            SwitchTab(true);
        }

        private Button MakeTabButton(string text)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.AutoSize = true;
            btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btn.Padding = new Padding(S(14), S(6), S(14), S(6));
            btn.Margin = Padding.Empty;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = Surface2Color;
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private void SwitchTab(bool showSettings)
        {
            _settingsPage.Visible = showSettings;
            _logsPage.Visible = !showSettings;
            _tabSettingsBtn.BackColor = showSettings ? BgColor : SurfaceColor;
            _tabSettingsBtn.ForeColor = showSettings ? TextColor : MutedColor;
            _tabLogsBtn.BackColor = showSettings ? SurfaceColor : BgColor;
            _tabLogsBtn.ForeColor = showSettings ? MutedColor : TextColor;
            if (!showSettings) RefreshLogs();
        }

        private void BuildSettingsPage(Panel page)
        {
            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Top;
            grid.AutoSize = true;
            grid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            grid.ColumnCount = 2;
            grid.Padding = new Padding(S(20), S(16), S(20), S(18));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            int row = 0;

            // 雲端網址
            _cloudUrlBox = MakeTextBox();
            _cloudUrlBox.Leave += delegate { SaveLocalConfig(); };
            AddFormRow(grid, row++, "雲端網址", _cloudUrlBox);

            // 連線密碼 + 顯示切換
            _authTokenBox = MakeTextBox();
            _authTokenBox.UseSystemPasswordChar = true;
            _authTokenBox.Leave += delegate { SaveLocalConfig(); };

            _toggleTokenBtn = MakeButton("顯示", false);
            _toggleTokenBtn.Click += delegate
            {
                _authTokenBox.UseSystemPasswordChar = !_authTokenBox.UseSystemPasswordChar;
                _toggleTokenBtn.Text = _authTokenBox.UseSystemPasswordChar ? "顯示" : "隱藏";
            };
            AddFormRow(grid, row++, "連線密碼", MakeInputWithButton(_authTokenBox, _toggleTokenBtn));

            // 立即同步 + 開啟網頁
            FlowLayoutPanel syncRow = MakeInlineFlow();
            _syncBtn = MakeButton("立即同步", true);
            _syncBtn.Click += delegate { TriggerSync(); };
            _openWebBtn = MakeButton("開啟網頁", false);
            _openWebBtn.Margin = new Padding(S(8), 0, 0, 0);
            _openWebBtn.Click += delegate
            {
                string url = _cloudUrlBox.Text.Trim();
                if (!string.IsNullOrEmpty(url))
                {
                    try { Process.Start(url); } catch { }
                }
            };
            syncRow.Controls.Add(_syncBtn);
            syncRow.Controls.Add(_openWebBtn);
            AddFormRow(grid, row++, "", syncRow);

            // 雲端摘要
            _summaryLabel = new Label();
            _summaryLabel.AutoSize = true;
            _summaryLabel.Dock = DockStyle.Fill;
            _summaryLabel.ForeColor = MutedColor;
            _summaryLabel.Margin = new Padding(0, S(2), 0, S(4));
            AddFormRow(grid, row++, "", _summaryLabel);

            // 分隔線
            Panel divider = new Panel();
            divider.Dock = DockStyle.Fill;
            divider.Height = 1;
            divider.BackColor = BorderColor;
            divider.Margin = new Padding(0, S(10), 0, S(12));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(divider, 0, row);
            grid.SetColumnSpan(divider, 2);
            row++;

            // 聽寫模式
            FlowLayoutPanel modeRow = MakeInlineFlow();
            _singleRadio = MakeRadio("單次聽寫");
            _realtimeRadio = MakeRadio("即時聽寫");
            _realtimeRadio.Margin = new Padding(S(16), 0, 0, 0);
            modeRow.Controls.Add(_singleRadio);
            modeRow.Controls.Add(_realtimeRadio);
            AddFormRow(grid, row++, "聽寫模式", modeRow);

            // 單次來源（本地儲存）
            _singleSourceCombo = new ComboBox();
            _singleSourceCombo.Width = S(210);
            _singleSourceCombo.Anchor = AnchorStyles.Left;
            _singleSourceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _singleSourceCombo.FlatStyle = FlatStyle.Flat;
            _singleSourceCombo.BackColor = SurfaceColor;
            _singleSourceCombo.ForeColor = TextColor;
            _singleSourceCombo.Margin = new Padding(0, S(5), 0, S(5));
            _singleSourceCombo.Items.AddRange(new object[] { "groq", "google", "mistral" });
            _singleSourceCombo.SelectedIndexChanged += delegate { SaveLocalConfig(); };
            AddFormRow(grid, row++, "單次來源", _singleSourceCombo);

            // 快捷鍵 + 測試麥克風
            _hotkeyBox = MakeTextBox();
            _hotkeyBox.ReadOnly = true;
            _hotkeyBox.Cursor = Cursors.Hand;
            _hotkeyBox.Enter += delegate
            {
                _recordingHotkey = true;
                _capturedKeys.Clear();
                _hotkeyBox.Text = "請按下單鍵或組合鍵...";
            };
            _hotkeyBox.Leave += delegate
            {
                _recordingHotkey = false;
                _capturedKeys.Clear();
                _hotkeyBox.Text = _config.hotkey;
            };
            _hotkeyBox.KeyDown += OnHotkeyBoxKeyDown;
            _hotkeyBox.KeyUp += OnHotkeyBoxKeyUp;

            _micTestBtn = MakeButton("測試麥克風", false);
            _micTestBtn.Click += delegate { RunMicTest(); };
            AddFormRow(grid, row++, "快捷鍵", MakeInputWithButton(_hotkeyBox, _micTestBtn));

            // 寫入方式
            _writeMethodCombo = new ComboBox();
            _writeMethodCombo.Width = S(210);
            _writeMethodCombo.Anchor = AnchorStyles.Left;
            _writeMethodCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _writeMethodCombo.FlatStyle = FlatStyle.Flat;
            _writeMethodCombo.BackColor = SurfaceColor;
            _writeMethodCombo.ForeColor = TextColor;
            _writeMethodCombo.Margin = new Padding(0, S(5), 0, S(5));
            _writeMethodCombo.Items.AddRange(new object[] { "Ctrl + V", "Ctrl + Shift + V", "Shift + Insert" });
            _writeMethodCombo.SelectedIndexChanged += delegate { SaveLocalConfig(); };
            AddFormRow(grid, row++, "寫入方式", _writeMethodCombo);

            // 功能開關（本地儲存）
            FlowLayoutPanel optsRow = MakeInlineFlow();
            optsRow.WrapContents = true;
            _polishCheck = MakeCheck("文字潤飾");
            _vocabCheck = MakeCheck("詞彙表");
            _vocabCheck.Margin = new Padding(S(16), 0, 0, 0);
            _soundCheck = MakeCheck("提示音");
            _soundCheck.Margin = new Padding(S(16), 0, 0, 0);
            optsRow.Controls.Add(_polishCheck);
            optsRow.Controls.Add(_vocabCheck);
            optsRow.Controls.Add(_soundCheck);
            AddFormRow(grid, row++, "功能開關", optsRow);

            page.Controls.Add(grid);
        }

        private void BuildLogsPage(Panel page)
        {
            _statsLabel = new Label();
            _statsLabel.Dock = DockStyle.Top;
            _statsLabel.AutoSize = true;
            _statsLabel.ForeColor = MutedColor;
            _statsLabel.Padding = new Padding(0, 0, 0, S(10));
            page.Controls.Add(_statsLabel);

            _logsBox = new TextBox();
            _logsBox.Dock = DockStyle.Fill;
            _logsBox.Multiline = true;
            _logsBox.ReadOnly = true;
            _logsBox.ScrollBars = ScrollBars.Vertical;
            _logsBox.WordWrap = true;
            _logsBox.BackColor = SurfaceColor;
            _logsBox.ForeColor = TextColor;
            _logsBox.BorderStyle = BorderStyle.FixedSingle;
            page.Controls.Add(_logsBox);
            _logsBox.BringToFront();
        }

        private void AddFormRow(TableLayoutPanel grid, int rowIndex, string labelText, Control field)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (!string.IsNullOrEmpty(labelText))
            {
                Label lbl = new Label();
                lbl.Text = labelText;
                lbl.AutoSize = true;
                lbl.Anchor = AnchorStyles.Left;
                lbl.ForeColor = MutedColor;
                lbl.Margin = new Padding(0, S(6), S(14), S(6));
                grid.Controls.Add(lbl, 0, rowIndex);
            }
            grid.Controls.Add(field, 1, rowIndex);
        }

        private TableLayoutPanel MakeInputWithButton(TextBox box, Button btn)
        {
            TableLayoutPanel pair = new TableLayoutPanel();
            pair.Dock = DockStyle.Fill;
            pair.AutoSize = true;
            pair.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            pair.ColumnCount = 2;
            pair.RowCount = 1;
            pair.Margin = new Padding(0, S(5), 0, S(5));
            pair.Padding = Padding.Empty;
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pair.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            box.Margin = Padding.Empty;
            box.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            btn.Margin = new Padding(S(8), 0, 0, 0);
            btn.Anchor = AnchorStyles.Left;

            pair.Controls.Add(box, 0, 0);
            pair.Controls.Add(btn, 1, 0);
            return pair;
        }

        private FlowLayoutPanel MakeInlineFlow()
        {
            FlowLayoutPanel flp = new FlowLayoutPanel();
            flp.Dock = DockStyle.Fill;
            flp.AutoSize = true;
            flp.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            flp.WrapContents = false;
            flp.Padding = Padding.Empty;
            flp.Margin = new Padding(0, S(5), 0, S(5));
            return flp;
        }

        private TextBox MakeTextBox()
        {
            TextBox tb = new TextBox();
            tb.Dock = DockStyle.Fill;
            tb.BackColor = SurfaceColor;
            tb.ForeColor = TextColor;
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.Margin = new Padding(0, S(5), 0, S(5));
            return tb;
        }

        private Button MakeButton(string text, bool primary)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.AutoSize = true;
            btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btn.Padding = new Padding(S(10), S(2), S(10), S(2));
            btn.Margin = Padding.Empty;
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = primary ? AccentColor : Surface2Color;
            btn.ForeColor = primary ? Color.White : TextColor;
            btn.FlatAppearance.BorderColor = primary ? AccentColor : BorderColor;
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private RadioButton MakeRadio(string text)
        {
            RadioButton rb = new RadioButton();
            rb.Text = text;
            rb.AutoSize = true;
            rb.Margin = Padding.Empty;
            rb.CheckedChanged += delegate { if (rb.Checked) SaveLocalConfig(); };
            return rb;
        }

        private CheckBox MakeCheck(string text)
        {
            CheckBox cb = new CheckBox();
            cb.Text = text;
            cb.AutoSize = true;
            cb.Margin = Padding.Empty;
            cb.CheckedChanged += delegate { SaveLocalConfig(); };
            return cb;
        }

        private void LoadConfigToUi()
        {
            _loadingUi = true;
            try
            {
                _cloudUrlBox.Text = _config.cloudUrl ?? "";
                _authTokenBox.Text = _config.authToken ?? "";
                _realtimeRadio.Checked = string.Equals(_config.dictMode, "realtime", StringComparison.OrdinalIgnoreCase);
                _singleRadio.Checked = !_realtimeRadio.Checked;

                string src = _config.singleSource ?? "";
                if (string.Equals(src, "google", StringComparison.OrdinalIgnoreCase)) _singleSourceCombo.SelectedIndex = 1;
                else if (string.Equals(src, "mistral", StringComparison.OrdinalIgnoreCase)) _singleSourceCombo.SelectedIndex = 2;
                else _singleSourceCombo.SelectedIndex = 0;
                _singleSourceCombo.Enabled = _singleRadio.Checked;

                _hotkeyBox.Text = string.IsNullOrWhiteSpace(_config.hotkey) ? "Right Ctrl" : _config.hotkey;

                if (string.Equals(_config.writeMethod, "ctrlshiftv", StringComparison.OrdinalIgnoreCase)) _writeMethodCombo.SelectedIndex = 1;
                else if (string.Equals(_config.writeMethod, "shiftinsert", StringComparison.OrdinalIgnoreCase)) _writeMethodCombo.SelectedIndex = 2;
                else _writeMethodCombo.SelectedIndex = 0;

                _polishCheck.Checked = _config.usePolish;
                _vocabCheck.Checked = _config.useVocab;
                _soundCheck.Checked = _config.sound;
            }
            finally
            {
                _loadingUi = false;
            }
        }

        private void SaveLocalConfig()
        {
            if (_loadingUi) return;
            _config.cloudUrl = _cloudUrlBox.Text.Trim();
            _config.authToken = _authTokenBox.Text.Trim();
            _config.dictMode = _realtimeRadio.Checked ? "realtime" : "single";
            _singleSourceCombo.Enabled = _singleRadio.Checked;
            if (_singleSourceCombo.SelectedIndex == 1) _config.singleSource = "google";
            else if (_singleSourceCombo.SelectedIndex == 2) _config.singleSource = "mistral";
            else _config.singleSource = "groq";
            if (_writeMethodCombo.SelectedIndex == 1) _config.writeMethod = "ctrlshiftv";
            else if (_writeMethodCombo.SelectedIndex == 2) _config.writeMethod = "shiftinsert";
            else _config.writeMethod = "ctrlv";
            _config.usePolish = _polishCheck.Checked;
            _config.useVocab = _vocabCheck.Checked;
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
            if (vk == 0x11) isRight = (GetKeyState(0xA3) & 0x8000) != 0;      // VK_RCONTROL
            else if (vk == 0x10) isRight = (GetKeyState(0xA1) & 0x8000) != 0; // VK_RSHIFT
            else if (vk == 0x12) isRight = (GetKeyState(0xA5) & 0x8000) != 0; // VK_RMENU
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
                        _summaryLabel.ForeColor = DangerColor;
                        _summaryLabel.Text = "同步失敗：" + (err ?? "連線錯誤");
                    }
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        public void RefreshCloudSummary()
        {
            _summaryLabel.ForeColor = MutedColor;
            if (string.IsNullOrWhiteSpace(_config.cloudUrl) || string.IsNullOrWhiteSpace(_config.authToken))
            {
                _summaryLabel.Text = "請填寫雲端網址與連線密碼後點擊「立即同步」。";
                return;
            }
            if (_cache == null || _cache.syncedAt <= 0 || _cache.settings == null)
            {
                _summaryLabel.Text = "尚未同步雲端設定，請點擊「立即同步」。";
                return;
            }

            DateTime dt = LogStore.FromUnixMs(_cache.syncedAt);

            string singleName = string.IsNullOrWhiteSpace(_config.singleSource) ? "groq" : _config.singleSource;
            _summaryLabel.Text = string.Format("已同步 {0:MM-dd HH:mm} · 單次：{1} · 即時：google", dt, singleName);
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
                catch { }
                finally
                {
                    cap.Dispose();
                    _micTesting = false;
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((Action)delegate
                        {
                            _micTestBtn.Text = "測試麥克風";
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
                "最近 7 天：字數 {0} · 時間 {1:F1}s · 次數 {2}",
                stats.chars,
                stats.duration,
                stats.count);

            if (entries.Count == 0)
            {
                _logsBox.ForeColor = MutedColor;
                _logsBox.Text = "尚無轉寫紀錄。";
                return;
            }

            _logsBox.ForeColor = TextColor;
            StringBuilder sb = new StringBuilder();
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                LogEntry e = entries[i];
                DateTime dt = LogStore.FromUnixMs(e.timestamp);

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
