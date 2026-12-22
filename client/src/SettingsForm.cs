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
        // 版面尺寸（邏輯像素，使用前經 S() 依 DPI 換算）
        private const int FieldHeight = 32;     // 輸入框、下拉選單、按鈕共用高度
        private const int RowGap = 10;          // 每列之間的間距
        private const int FieldPadX = 8;        // 輸入框文字左右留白
        private const int ButtonWidth = 110;
        private const int ComboWidth = 210;
        private const int LabelGapX = 14;       // 左側標籤與欄位的距離
        private const int ButtonGapX = 8;       // 按鈕與相鄰元件的距離
        private const int OptionGapX = 16;      // 同列單選／勾選項之間的距離
        private const int PagePadX = 20;
        private const int PagePadTop = 16;
        private const int PagePadBottom = 18;
        private const int TabPadX = 14;
        private const int TabPadY = 6;
        private const int WindowWidth = 600;
        private const int WindowHeight = 524;
        private const int WindowMinWidth = 520;
        private const int WindowMinHeight = 440;
        private const int MicTestRecordMs = 5000;

        // 原生 Flat 下拉選單停用時，外框改灰、兩圈內框改淺灰；內框右緣緊貼箭頭區，箭頭區因此看起來往左變寬 2px。
        // 繪製完後依 WinForms FlatComboAdapter 的幾何，把這幾圈框一律蓋回啟用時的顏色，兩種狀態寬度一致
        private sealed class FlatCombo : ComboBox
        {
            private const int WM_PAINT = 0x000F;

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != WM_PAINT) return;

                Rectangle outer = new Rectangle(0, 0, Width - 1, Height - 1);
                int arrowW = SystemInformation.HorizontalScrollBarArrowWidth;
                Rectangle inner = new Rectangle(1, 1, outer.Width - arrowW - 2, outer.Height - 2);
                Rectangle innerInner = new Rectangle(2, 2, inner.Width - 2, inner.Height - 2);
                int arrowX = inner.Right + 1;

                using (Graphics g = Graphics.FromHwnd(Handle))
                using (Pen outerPen = new Pen(SystemColors.Window))
                using (Pen innerPen = new Pen(BackColor))
                {
                    g.DrawRectangle(outerPen, outer);
                    g.DrawRectangle(outerPen, new Rectangle(arrowX, 0, outer.Right - arrowX, outer.Height));
                    g.DrawRectangle(innerPen, inner);
                    g.DrawRectangle(innerPen, innerInner);
                }
            }
        }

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
        // 錄製中按過的一般鍵，以及最近一次按下時的完整組合（修飾鍵 + 一般鍵）
        private readonly HashSet<string> _capturedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _capturedCombo = new List<string>();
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
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = new Font("Microsoft YaHei", 11f, FontStyle.Regular, GraphicsUnit.Point);
            ClientSize = new Size(S(WindowWidth), S(WindowHeight));
            MinimumSize = new Size(S(WindowMinWidth), S(WindowMinHeight));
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
            tabBorder.BackColor = Theme.Border;

            // 頂部平鋪雙頁籤
            FlowLayoutPanel tabBar = new FlowLayoutPanel();
            tabBar.Dock = DockStyle.Top;
            tabBar.AutoSize = true;
            tabBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            tabBar.WrapContents = false;
            tabBar.BackColor = Theme.Surface;
            tabBar.Padding = new Padding(S(ButtonGapX), 0, S(ButtonGapX), 0);
            tabBar.Margin = Padding.Empty;

            _tabSettingsBtn = MakeTabButton("設定");
            _tabSettingsBtn.Click += delegate { SwitchTab(true); };
            _tabLogsBtn = MakeTabButton("紀錄");
            _tabLogsBtn.Click += delegate { SwitchTab(false); };

            tabBar.Controls.Add(_tabSettingsBtn);
            tabBar.Controls.Add(_tabLogsBtn);

            _settingsPage = new Panel();
            _settingsPage.Dock = DockStyle.Fill;
            _settingsPage.BackColor = Theme.Bg;
            _settingsPage.AutoScroll = true;
            BuildSettingsPage(_settingsPage);

            _logsPage = new Panel();
            _logsPage.Dock = DockStyle.Fill;
            _logsPage.BackColor = Theme.Bg;
            _logsPage.Padding = PagePadding();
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
            btn.Padding = new Padding(S(TabPadX), S(TabPadY), S(TabPadX), S(TabPadY));
            btn.Margin = Padding.Empty;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = Theme.Surface2;
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private void SwitchTab(bool showSettings)
        {
            _settingsPage.Visible = showSettings;
            _logsPage.Visible = !showSettings;
            _tabSettingsBtn.BackColor = showSettings ? Theme.Bg : Theme.Surface;
            _tabSettingsBtn.ForeColor = showSettings ? Theme.Text : Theme.Muted;
            _tabLogsBtn.BackColor = showSettings ? Theme.Surface : Theme.Bg;
            _tabLogsBtn.ForeColor = showSettings ? Theme.Muted : Theme.Text;
            if (!showSettings) RefreshLogs();
        }

        private void BuildSettingsPage(Panel page)
        {
            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Top;
            grid.AutoSize = true;
            grid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            grid.ColumnCount = 2;
            grid.Padding = PagePadding();
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            int row = 0;

            // 雲端網址
            FieldBox cloudUrlField = MakeField();
            _cloudUrlBox = cloudUrlField.Input;
            _cloudUrlBox.Leave += delegate { SaveLocalConfig(); };
            AddFormRow(grid, row++, "雲端網址", cloudUrlField);

            // 連線密碼 + 顯示切換
            FieldBox authTokenField = MakeField();
            _authTokenBox = authTokenField.Input;
            _authTokenBox.UseSystemPasswordChar = true;
            _authTokenBox.Leave += delegate { SaveLocalConfig(); };

            _toggleTokenBtn = MakeButton("顯示", false);
            _toggleTokenBtn.Click += delegate
            {
                _authTokenBox.UseSystemPasswordChar = !_authTokenBox.UseSystemPasswordChar;
                _toggleTokenBtn.Text = _authTokenBox.UseSystemPasswordChar ? "顯示" : "隱藏";
            };
            AddFormRow(grid, row++, "連線密碼", MakeInputWithButton(authTokenField, _toggleTokenBtn));

            // 立即同步 + 開啟網頁
            FlowLayoutPanel syncRow = MakeInlineFlow();
            _syncBtn = MakeButton("立即同步", true);
            _syncBtn.Click += delegate { TriggerSync(); };
            _openWebBtn = MakeButton("開啟網頁", false);
            _openWebBtn.Margin = new Padding(S(ButtonGapX), 0, 0, 0);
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
            _summaryLabel.Anchor = AnchorStyles.Left;
            _summaryLabel.ForeColor = Theme.Muted;
            _summaryLabel.Margin = Padding.Empty;
            AddFormRow(grid, row++, "", _summaryLabel);

            // 分隔線：上下各留半個列距，加上相鄰列自身的半個列距，剛好等於一個列距
            Panel divider = new Panel();
            divider.Dock = DockStyle.Fill;
            divider.Height = 1;
            divider.BackColor = Theme.Border;
            divider.Margin = new Padding(0, S(RowGap / 2), 0, S(RowGap / 2));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(divider, 0, row);
            grid.SetColumnSpan(divider, 2);
            row++;

            // 聽寫模式
            FlowLayoutPanel modeRow = MakeInlineFlow();
            _singleRadio = MakeRadio("單次聽寫");
            _realtimeRadio = MakeRadio("即時聽寫");
            _realtimeRadio.Margin = new Padding(S(OptionGapX), 0, 0, 0);
            modeRow.Controls.Add(_singleRadio);
            modeRow.Controls.Add(_realtimeRadio);
            AddFormRow(grid, row++, "聽寫模式", modeRow);

            // 單次來源（本地儲存）
            _singleSourceCombo = MakeCombo("groq", "google", "mistral");
            AddFormRow(grid, row++, "單次來源", _singleSourceCombo);

            // 快捷鍵 + 測試麥克風
            // 取得鍵盤焦點（含視窗切回來）或點擊時開始錄製；失去焦點（含切到別的視窗）時結束
            FieldBox hotkeyField = MakeField();
            _hotkeyBox = hotkeyField.Input;
            _hotkeyBox.ReadOnly = true;
            _hotkeyBox.Cursor = Cursors.Hand;
            _hotkeyBox.GotFocus += delegate { StartHotkeyRecording(); };
            _hotkeyBox.MouseDown += delegate { StartHotkeyRecording(); };
            _hotkeyBox.LostFocus += delegate { EndHotkeyRecording(); };
            _hotkeyBox.KeyDown += OnHotkeyBoxKeyDown;
            _hotkeyBox.KeyUp += OnHotkeyBoxKeyUp;

            _micTestBtn = MakeButton("測試麥克風", false);
            _micTestBtn.Click += delegate { RunMicTest(); };
            AddFormRow(grid, row++, "快捷鍵", MakeInputWithButton(hotkeyField, _micTestBtn));

            // 寫入方式
            _writeMethodCombo = MakeCombo("Ctrl + V", "Ctrl + Shift + V", "Shift + Insert");
            AddFormRow(grid, row++, "寫入方式", _writeMethodCombo);

            // 功能開關（本地儲存）
            FlowLayoutPanel optsRow = MakeInlineFlow();
            _polishCheck = MakeCheck("文字潤飾");
            _vocabCheck = MakeCheck("詞彙表");
            _vocabCheck.Margin = new Padding(S(OptionGapX), 0, 0, 0);
            _soundCheck = MakeCheck("提示音");
            _soundCheck.Margin = new Padding(S(OptionGapX), 0, 0, 0);
            optsRow.Controls.Add(_polishCheck);
            optsRow.Controls.Add(_vocabCheck);
            optsRow.Controls.Add(_soundCheck);
            AddFormRow(grid, row++, "功能開關", optsRow);

            // 膠囊位置：拖曳後會記住，這裡可以恢復成主螢幕底部置中
            Button resetCapsuleBtn = MakeButton("恢復預設", false);
            resetCapsuleBtn.Click += delegate { _controller.ResetCapsulePosition(); };
            AddFormRow(grid, row++, "膠囊位置", resetCapsuleBtn);

            page.Controls.Add(grid);
        }

        private void BuildLogsPage(Panel page)
        {
            _statsLabel = new Label();
            _statsLabel.Dock = DockStyle.Top;
            _statsLabel.AutoSize = true;
            _statsLabel.ForeColor = Theme.Muted;
            _statsLabel.Padding = new Padding(0, 0, 0, S(RowGap));
            page.Controls.Add(_statsLabel);

            _logsBox = new TextBox();
            _logsBox.Dock = DockStyle.Fill;
            _logsBox.Multiline = true;
            _logsBox.ReadOnly = true;
            _logsBox.ScrollBars = ScrollBars.Vertical;
            _logsBox.WordWrap = true;
            _logsBox.BackColor = Theme.Surface;
            _logsBox.ForeColor = Theme.Text;
            _logsBox.BorderStyle = BorderStyle.FixedSingle;
            page.Controls.Add(_logsBox);
            _logsBox.BringToFront();
        }

        // 每列固定同一高度（欄位高 + 列距），元件在列內垂直置中，列與列的間距因此一致
        private void AddFormRow(TableLayoutPanel grid, int rowIndex, string labelText, Control field)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(FieldHeight + RowGap)));
            if (!string.IsNullOrEmpty(labelText))
            {
                Label lbl = new Label();
                lbl.Text = labelText;
                lbl.AutoSize = true;
                lbl.Anchor = AnchorStyles.Left;
                lbl.ForeColor = Theme.Muted;
                lbl.Margin = new Padding(0, 0, S(LabelGapX), 0);
                grid.Controls.Add(lbl, 0, rowIndex);
            }
            grid.Controls.Add(field, 1, rowIndex);
        }

        private TableLayoutPanel MakeInputWithButton(FieldBox field, Button btn)
        {
            TableLayoutPanel pair = new TableLayoutPanel();
            pair.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            pair.AutoSize = true;
            pair.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            pair.ColumnCount = 2;
            pair.RowCount = 1;
            pair.Margin = Padding.Empty;
            pair.Padding = Padding.Empty;
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pair.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            btn.Margin = new Padding(S(ButtonGapX), 0, 0, 0);

            pair.Controls.Add(field, 0, 0);
            pair.Controls.Add(btn, 1, 0);
            return pair;
        }

        private FlowLayoutPanel MakeInlineFlow()
        {
            FlowLayoutPanel flp = new FlowLayoutPanel();
            flp.Anchor = AnchorStyles.Left;
            flp.AutoSize = true;
            flp.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            flp.WrapContents = false;
            flp.Padding = Padding.Empty;
            flp.Margin = Padding.Empty;
            return flp;
        }

        private Padding PagePadding()
        {
            return new Padding(S(PagePadX), S(PagePadTop), S(PagePadX), S(PagePadBottom));
        }

        // 單行 TextBox 的高度由字型決定、無法直接拉高，因此放進同高的底框內垂直置中；版面放 FieldBox，讀寫用 Input
        private sealed class FieldBox : Panel
        {
            public readonly TextBox Input = new TextBox();

            public FieldBox(Font font, int height, int padX)
            {
                Input.Font = font;
                Input.BorderStyle = BorderStyle.None;
                Input.BackColor = Theme.Surface;
                Input.ForeColor = Theme.Text;
                Input.Dock = DockStyle.Top;

                Height = height;
                Anchor = AnchorStyles.Left | AnchorStyles.Right;
                Margin = Padding.Empty;
                BackColor = Theme.Surface;
                Padding = new Padding(padX, (height - Input.PreferredHeight) / 2, padX, 0);
                ResizeRedraw = true;
                Click += delegate { Input.Focus(); };
                Controls.Add(Input);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (Pen pen = new Pen(Theme.Border))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                }
            }
        }

        private FieldBox MakeField()
        {
            return new FieldBox(Font, S(FieldHeight), S(FieldPadX));
        }

        private ComboBox MakeCombo(params object[] items)
        {
            ComboBox cb = new FlatCombo();
            cb.Width = S(ComboWidth);
            cb.Anchor = AnchorStyles.Left;
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.FlatStyle = FlatStyle.Flat;
            cb.BackColor = Theme.Surface;
            cb.ForeColor = Theme.Text;
            cb.Margin = Padding.Empty;
            cb.Items.AddRange(items);
            cb.SelectedIndexChanged += delegate { SaveLocalConfig(); };
            // 下拉選單高度只能透過自繪的 ItemHeight 調整，外框比 ItemHeight 多 6px
            cb.DrawMode = DrawMode.OwnerDrawFixed;
            cb.ItemHeight = S(FieldHeight) - 6;
            cb.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                e.DrawBackground();
                if (e.Index < 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                int inset = S(FieldPadX) - 4;
                Rectangle textRect = new Rectangle(e.Bounds.X + inset, e.Bounds.Y, e.Bounds.Width - inset, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, cb.Items[e.Index].ToString(), cb.Font, textRect,
                    !cb.Enabled ? Theme.Muted : selected ? SystemColors.HighlightText : cb.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            };
            return cb;
        }

        private Button MakeButton(string text, bool primary)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Size = new Size(S(ButtonWidth), S(FieldHeight));
            btn.Anchor = AnchorStyles.Left;
            btn.Margin = Padding.Empty;
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = primary ? Theme.Accent : Theme.Surface2;
            btn.ForeColor = primary ? Color.White : Theme.Text;
            btn.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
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
        // 即時聽寫不使用單次來源，也不套用潤飾：潤飾取消勾選、不能按、文字變灰
        private void ApplyDictModeToOptions()
        {
            bool single = _singleRadio.Checked;
            _singleSourceCombo.Enabled = single;
            _polishCheck.AutoCheck = single;
            _polishCheck.ForeColor = single ? Theme.Text : Theme.Muted;
            if (!single) _polishCheck.Checked = false;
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
                ApplyDictModeToOptions();

                _hotkeyBox.Text = string.IsNullOrWhiteSpace(_config.hotkey) ? "Right Ctrl" : _config.hotkey;

                if (string.Equals(_config.writeMethod, "ctrlshiftv", StringComparison.OrdinalIgnoreCase)) _writeMethodCombo.SelectedIndex = 1;
                else if (string.Equals(_config.writeMethod, "shiftinsert", StringComparison.OrdinalIgnoreCase)) _writeMethodCombo.SelectedIndex = 2;
                else _writeMethodCombo.SelectedIndex = 0;

                _polishCheck.Checked = _config.usePolish && _singleRadio.Checked;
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
            ApplyDictModeToOptions();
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

        private void StartHotkeyRecording()
        {
            if (_recordingHotkey) return;
            _recordingHotkey = true;
            _controller.SetHotkeyPaused(true);
            _capturedKeys.Clear();
            _capturedCombo.Clear();
            _hotkeyBox.Text = "請按下快捷鍵，Esc 取消";
        }

        // 結束錄製（取消或存檔後）：恢復全域快捷鍵與顯示文字，不依賴焦點移動
        private void EndHotkeyRecording()
        {
            if (!_recordingHotkey) return;
            _recordingHotkey = false;
            _controller.SetHotkeyPaused(false);
            _capturedKeys.Clear();
            _capturedCombo.Clear();
            _hotkeyBox.Text = _config.hotkey;
        }

        private void OnHotkeyBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (!_recordingHotkey) return;
            e.SuppressKeyPress = true;
            e.Handled = true;

            Keys code = e.KeyCode;
            if (code == Keys.Escape)
            {
                EndHotkeyRecording();
                return;
            }
            // 修飾鍵每次直接查詢六個分左右的實際狀態（含錄製開始前就按著的），一般鍵從事件累計
            if (code != Keys.ControlKey && code != Keys.ShiftKey && code != Keys.Menu)
            {
                _capturedKeys.Add(HotkeyManager.NormalizeKeyName((int)code, false));
            }
            _capturedCombo.Clear();
            foreach (KeyValuePair<string, int> mod in HotkeyManager.ModifierVks)
            {
                if ((GetKeyState(mod.Value) & 0x8000) != 0) _capturedCombo.Add(mod.Key);
            }
            _capturedCombo.AddRange(_capturedKeys);
            _hotkeyBox.Text = HotkeyManager.FormatHotkey(_capturedCombo);
        }

        // 第一個鍵放開時判定
        private void OnHotkeyBoxKeyUp(object sender, KeyEventArgs e)
        {
            if (!_recordingHotkey || _capturedCombo.Count == 0) return;
            List<string> keys = new List<string>(_capturedCombo);
            string combo = HotkeyManager.FormatHotkey(keys);
            string error = HotkeyManager.Validate(keys);
            if (error == null && HotkeyManager.IsTakenByOtherApp(keys)) error = "已被其他程式使用";
            if (error != null)
            {
                // 不可用：顯示原因並繼續錄製，按 Esc 或點別處即取消
                _capturedKeys.Clear();
                _capturedCombo.Clear();
                _hotkeyBox.Text = combo + " 不可用：" + error;
                return;
            }
            _config.hotkey = combo;
            _controller.UpdateHotkey(combo);
            LocalStore.SaveConfig(_config);
            EndHotkeyRecording();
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
                        _summaryLabel.ForeColor = Theme.Danger;
                        _summaryLabel.Text = "同步失敗：" + (err ?? "連線錯誤");
                    }
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        public void RefreshCloudSummary()
        {
            _summaryLabel.ForeColor = Theme.Muted;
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
                    Thread.Sleep(MicTestRecordMs);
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
                _logsBox.ForeColor = Theme.Muted;
                _logsBox.Text = "尚無轉寫紀錄。";
                return;
            }

            _logsBox.ForeColor = Theme.Text;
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
