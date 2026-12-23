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

        [StructLayout(LayoutKind.Sequential)]
        private struct SCROLLINFO
        {
            public uint cbSize;
            public uint fMask;
            public int nMin;
            public int nMax;
            public uint nPage;
            public int nPos;
            public int nTrackPos;
        }

        [DllImport("user32.dll")]
        private static extern bool GetScrollInfo(IntPtr hwnd, int nBar, ref SCROLLINFO lpsi);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private const int SB_VERT = 1;
        private const uint SIF_RANGE = 0x1, SIF_PAGE = 0x2, SIF_POS = 0x4;
        private const int EM_LINESCROLL = 0x00B6;
        private const int EM_GETFIRSTVISIBLELINE = 0x00CE;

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
        private FlatButton _syncBtn;
        private Button _openWebBtn;
        private Label _summaryLabel;

        private RadioButton _singleRadio;
        private RadioButton _realtimeRadio;
        private ComboBox _singleSourceCombo;
        private TextBox _hotkeyBox;
        private Label _hotkeyHint;
        private ComboBox _writeMethodCombo;
        private CheckBox _polishCheck;
        private CheckBox _vocabCheck;
        private CheckBox _soundCheck;
        private FlatButton _micTestBtn;

        private Label _statsLabel;
        private TextBox _logsBox;

        private bool _loadingUi;
        private bool _recordingHotkey;
        // 錄製中按過的一般鍵，以及最近一次按下時的完整組合（修飾鍵 + 一般鍵）
        private readonly HashSet<string> _capturedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _capturedCombo = new List<string>();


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
            Icon = LoadAppIcon();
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
            RefreshLogs(true);

            _controller.OnLogsUpdated += delegate
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke((Action)delegate { RefreshLogs(false); });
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

        // build.ps1 以 /resource 內嵌的多尺寸圖示；未內嵌（例如 test.ps1 編譯）時回傳 null 使用預設圖示
        private static Icon LoadAppIcon()
        {
            try
            {
                using (System.IO.Stream s = typeof(SettingsForm).Assembly.GetManifestResourceStream("AirAsrClient.app.ico"))
                {
                    return s == null ? null : new Icon(s);
                }
            }
            catch
            {
                return null;
            }
        }

        private static void ApplyDarkTitleBar(IntPtr hwnd)
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int black = 0x00000000;
            DwmSetWindowAttribute(hwnd, 34, ref black, sizeof(int)); // DWMWA_BORDER_COLOR
            DwmSetWindowAttribute(hwnd, 35, ref black, sizeof(int)); // DWMWA_CAPTION_COLOR
        }

        private static void ApplyDarkScrollBar(IntPtr hwnd)
        {
            SetWindowTheme(hwnd, "DarkMode_Explorer", null);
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
            if (!showSettings) RefreshLogs(true);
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
            _singleSourceCombo = MakeCombo(Providers.SingleSourceNames);
            AddFormRow(grid, row++, "單次來源", _singleSourceCombo);

            // 快捷鍵
            // 取得鍵盤焦點（含視窗切回來）或點擊時開始錄製；失去焦點（含切到別的視窗）時結束
            FieldBox hotkeyField = MakeField();
            // 與下拉選單同寬，不跟著視窗拉長（FieldBox 預設左右貼齊）
            hotkeyField.Anchor = AnchorStyles.Left;
            hotkeyField.Width = S(ComboWidth);
            _hotkeyBox = hotkeyField.Input;
            _hotkeyBox.ReadOnly = true;
            _hotkeyBox.Cursor = Cursors.Hand;
            _hotkeyBox.GotFocus += delegate { StartHotkeyRecording(); };
            _hotkeyBox.MouseDown += delegate { StartHotkeyRecording(); };
            _hotkeyBox.LostFocus += delegate { EndHotkeyRecording(); };
            _hotkeyBox.KeyDown += OnHotkeyBoxKeyDown;
            _hotkeyBox.KeyUp += OnHotkeyBoxKeyUp;

            // 框內只放按鍵；提示與不可用的原因放在框右邊，框維持與下拉選單同寬，長句也不會被切掉
            _hotkeyHint = new Label();
            _hotkeyHint.AutoSize = false;
            _hotkeyHint.AutoEllipsis = true;
            _hotkeyHint.Dock = DockStyle.Fill;
            _hotkeyHint.TextAlign = ContentAlignment.MiddleLeft;
            _hotkeyHint.ForeColor = Theme.Muted;
            _hotkeyHint.Margin = new Padding(S(ButtonGapX), 0, 0, 0);
            TableLayoutPanel hotkeyRow = new TableLayoutPanel();
            hotkeyRow.Dock = DockStyle.Fill;
            hotkeyRow.ColumnCount = 2;
            hotkeyRow.RowCount = 1;
            hotkeyRow.Margin = Padding.Empty;
            hotkeyRow.Padding = Padding.Empty;
            hotkeyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hotkeyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            hotkeyRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            hotkeyRow.Controls.Add(hotkeyField, 0, 0);
            hotkeyRow.Controls.Add(_hotkeyHint, 1, 0);
            AddFormRow(grid, row++, "快捷鍵", hotkeyRow);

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

            // 膠囊：試錄會叫出膠囊錄 5 秒再回放，順便看位置、拖到想要的地方；拖曳後會記住，可恢復成主螢幕底部置中
            FlowLayoutPanel capsuleRow = MakeInlineFlow();
            _micTestBtn = MakeButton("試錄 5 秒", false);
            _micTestBtn.Click += delegate { RunCapsuleTest(); };
            Button resetCapsuleBtn = MakeButton("恢復預設位置", false);
            resetCapsuleBtn.Margin = new Padding(S(ButtonGapX), 0, 0, 0);
            resetCapsuleBtn.Click += delegate { _controller.ResetCapsulePosition(); };
            capsuleRow.Controls.Add(_micTestBtn);
            capsuleRow.Controls.Add(resetCapsuleBtn);
            AddFormRow(grid, row++, "膠囊", capsuleRow);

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

        // WinForms 的 Enabled = false 會用系統的停用色畫字，在深色底上變成看不清的深色。
        // 所以不能按的狀態用 Available 表示：不能按時字變灰（與停用的下拉選單同一個 Theme.Muted）、底色改成一般按鈕、
        // 滑鼠移過不變色、點擊與鍵盤觸發都不作用
        private sealed class FlatButton : Button
        {
            private readonly bool _primary;
            private bool _available = true;

            public FlatButton(bool primary)
            {
                _primary = primary;
                ApplyLook();
            }

            public bool Available
            {
                get { return _available; }
                set
                {
                    if (_available == value) return;
                    _available = value;
                    ApplyLook();
                }
            }

            private void ApplyLook()
            {
                bool accent = _primary && _available;
                BackColor = accent ? Theme.Accent : Theme.Surface2;
                ForeColor = !_available ? Theme.Muted : (_primary ? Color.White : Theme.Text);
                FlatAppearance.BorderColor = accent ? Theme.Accent : Theme.Border;
                // Color.Empty 代表用預設的滑鼠移過效果；不能按時固定成底色，看起來不會有反應
                FlatAppearance.MouseOverBackColor = _available ? Color.Empty : BackColor;
                FlatAppearance.MouseDownBackColor = _available ? Color.Empty : BackColor;
                Cursor = _available ? Cursors.Hand : Cursors.Default;
            }

            protected override void OnClick(EventArgs e)
            {
                if (_available) base.OnClick(e);
            }
        }

        private FlatButton MakeButton(string text, bool primary)
        {
            FlatButton btn = new FlatButton(primary);
            btn.Text = text;
            btn.Size = new Size(S(ButtonWidth), S(FieldHeight));
            btn.Anchor = AnchorStyles.Left;
            btn.Margin = Padding.Empty;
            btn.FlatStyle = FlatStyle.Flat;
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

                _singleSourceCombo.SelectedIndex = Array.IndexOf(Providers.SingleSourceNames, Providers.NormalizeSingleSource(_config.singleSource));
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
            int srcIndex = _singleSourceCombo.SelectedIndex;
            _config.singleSource = Providers.SingleSourceNames[srcIndex >= 0 ? srcIndex : 0];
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
            _hotkeyBox.Text = "請按下快捷鍵";
            SetHotkeyHint("Esc 取消", false);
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
            SetHotkeyHint("", false);
        }

        private void SetHotkeyHint(string text, bool isError)
        {
            _hotkeyHint.Text = text;
            _hotkeyHint.ForeColor = isError ? Theme.Danger : Theme.Muted;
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
            SetHotkeyHint("Esc 取消", false);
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
                // 框裡留著剛按的組合，原因用紅字寫在旁邊
                _hotkeyBox.Text = combo;
                SetHotkeyHint("不可用：" + error, true);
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

            _syncBtn.Available = false;
            _syncBtn.Text = "同步中...";

            Thread t = new Thread(delegate()
            {
                string err;
                CloudCache updated = CloudClient.SyncSettings(_config.cloudUrl, _config.authToken, out err);
                BeginInvoke((Action)delegate
                {
                    _syncBtn.Available = true;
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

            _summaryLabel.Text = string.Format("已同步 {0:MM-dd HH:mm}，{1}", dt, Providers.DescribeCloudSources(_cache.settings));
        }

        // 試錄走膠囊：計時、音量條、回放進度都看膠囊，按鈕只在進行中停用
        private void RunCapsuleTest()
        {
            if (!_micTestBtn.Available) return;
            bool started = _controller.StartCapsuleTest(delegate
            {
                if (!IsDisposed) _micTestBtn.Available = true;
            });
            if (started) _micTestBtn.Available = false;
        }

        // 最新的在最下面。打開視窗、切到紀錄分頁時捲到底；有新紀錄進來時，原本停在最底下才跟著捲，
        // 往上翻在看舊紀錄時維持原本的位置。反白一律保留（換掉 Text 會清掉反白並跳回頂端，所以記下來再放回去）。
        // 分頁沒顯示時不重組全文，切過來時會整個重新整理
        public void RefreshLogs(bool scrollToEnd)
        {
            if (!scrollToEnd && !_logsPage.Visible) return;

            List<LogEntry> entries = LogStore.LoadAndPrune();
            LogStats stats = LogStore.ComputeStats(entries);

            _statsLabel.Text = LogStore.FormatStats(stats);

            if (entries.Count == 0)
            {
                _logsBox.ForeColor = Theme.Muted;
                _logsBox.Text = "尚無轉寫紀錄。";
                return;
            }

            _logsBox.ForeColor = Theme.Text;
            // 視窗還沒建立（啟動時）：沒有位置可保留，切到分頁時會捲到底
            if (!_logsBox.IsHandleCreated)
            {
                _logsBox.Text = LogStore.FormatEntries(entries);
                return;
            }

            bool follow = scrollToEnd || IsLogsAtBottom();
            int firstLine = FirstVisibleLogLine();
            int selStart = _logsBox.SelectionStart;
            int selLength = _logsBox.SelectionLength;

            _logsBox.Text = LogStore.FormatEntries(entries);

            int len = _logsBox.TextLength;
            _logsBox.SelectionStart = Math.Min(selStart, len);
            _logsBox.SelectionLength = Math.Min(selLength, len - _logsBox.SelectionStart);
            // 捲動的單位是畫面上的行（含自動換行），和 EM_GETFIRSTVISIBLELINE、GetLineFromCharIndex 相同；超出範圍會停在底
            int target = follow ? _logsBox.GetLineFromCharIndex(len) : firstLine;
            SendMessage(_logsBox.Handle, EM_LINESCROLL, IntPtr.Zero, new IntPtr(target - FirstVisibleLogLine()));
        }

        private int FirstVisibleLogLine()
        {
            return (int)SendMessage(_logsBox.Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero);
        }

        // 沒有捲軸（內容放得下）也算在最底下
        private bool IsLogsAtBottom()
        {
            SCROLLINFO si = new SCROLLINFO();
            si.cbSize = (uint)Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = SIF_RANGE | SIF_PAGE | SIF_POS;
            if (!GetScrollInfo(_logsBox.Handle, SB_VERT, ref si)) return true;
            // 範圍單位是行，nMax 是最後一行的編號：最後一行在畫面內時 nPos + nPage 會超過 nMax
            return si.nPage == 0 || si.nPos + (int)si.nPage > si.nMax;
        }
    }
}
