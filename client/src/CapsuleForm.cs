using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AirAsrClient
{
    public sealed class CapsuleForm : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int ULW_ALPHA = 0x02;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd,
            IntPtr hdcDst,
            ref POINT pptDst,
            ref SIZE psize,
            IntPtr hdcSrc,
            ref POINT pptSrc,
            int crKey,
            ref BLENDFUNCTION pblend,
            int dwFlags);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int MDT_EFFECTIVE_DPI = 0;

        private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmod, WinEventProc proc,
            uint idProcess, uint idThread, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int maxCount);

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const int OBJID_WINDOW = 0;
        // 焦點換了之後等這麼久才跟過去：Alt+Tab、開始功能表這類過程中焦點會短暫經過其他視窗，只認最後停下來的那個
        private const int FollowDelayMs = 150;

        // 尺寸為邏輯像素，繪製時乘上 DPI 比例
        private const int SingleW = 150;        // 上方計時膠囊
        private const int SingleH = 48;
        private const int RealtimeW = 360;      // 即時模式下方文字膠囊（固定寬，超過以省略號截斷）
        private const int ErrorW = 300;
        private const int ErrorH = SingleH;
        private const float FilletR = 10f;      // 上下膠囊之間凹弧的半徑
        private const float TextPadX = 14f;     // 文字與內凹區左右邊緣的距離
        private const string TextSample = "國";  // 以中文字的字面高度定位，內容不同時行位置也不跳動
        private const float Radius = CapsuleRenderer.Radius;
        private const float Rim = CapsuleRenderer.Rim;
        private const int BottomMargin = 36;
        private const int ErrorShowMs = 5000;

        // 與主視窗相同的深藍灰；錯誤時底色不變，只把文字改成亮紅
        private static readonly Color Bg = Theme.Surface2;
        private static readonly Color ErrorText = Color.FromArgb(255, 123, 114);

        // 字級為邏輯像素（最低 14），繪製時乘上 DPI 比例
        private const float TextPx = 14f;
        private const float MaxBarH = 20f;      // 音量條最大高度

        // 字面（實際筆畫）相對於行頂的上下緣，單位為邏輯像素，由字型輪廓量出
        private static bool _metricsReady;
        private static float _textInkTop, _textInkBottom;

        // 即時模式 = 單次膠囊（上，內容位置完全不變）+ 同高的文字膠囊（下，文字置中），兩者重疊 Overlap
        private const int Overlap = 14;
        private const int RealtimeH = 2 * SingleH - Overlap;
        private const float RtBotTop = SingleH - Overlap;           // 下方膠囊外框頂邊
        private const float RtTextCenterY = RtBotTop + SingleH / 2f;

        private static void EnsureMetrics()
        {
            if (_metricsReady) return;
            using (Font font = CreateTextFont(1f))
            {
                MeasureInk(font, TextSample, out _textInkTop, out _textInkBottom);
            }
            _metricsReady = true;
        }

        // 量測用的字型家族取自 Font 物件：字型不存在時 Font 會自動換成替代字型（new FontFamily 則會直接丟例外），
        // 量到的就是實際繪製用的那套字型
        internal static void MeasureInk(Font font, string sample, out float top, out float bottom)
        {
            // 用放大 50 倍的輪廓量測再縮回，避免小字級的捨入誤差
            const float k = 50f;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddString(sample, font.FontFamily, (int)font.Style, font.Size * k, PointF.Empty, StringFormat.GenericDefault);
                RectangleF b = p.GetBounds();
                top = b.Top / k;
                bottom = b.Bottom / k;
            }
        }


        private readonly Timer _errorTimer;
        private Bitmap _bgCache;
        private string _bgKey;
        private Point _anchor;          // 計時膠囊左上角（螢幕裝置像素）
        private Rectangle _area;        // 膠囊這次顯示所在螢幕的工作區
        private bool _isRealtime;
        private int _elapsedSeconds;
        private readonly float[] _bars = new float[6];
        private string _previewText = "";
        private string _errorText = "";
        private bool _processing;
        private bool _dragging;
        private bool _dragMoved;
        private Point _dragStartScreen;
        private Point _dragStartAnchor;
        private Action<double, double> _onPositionSaved;
        private double _relX = -1, _relY = -1;  // 目前使用的相對位置，換螢幕時用它在新螢幕上重算
        private readonly Timer _followTimer;
        private readonly WinEventProc _foregroundProc; // 存成欄位，避免委派被 GC 回收後系統還在呼叫
        private IntPtr _foregroundHook = IntPtr.Zero;

        public CapsuleForm(Action<double, double> onPositionSaved)
        {
            _onPositionSaved = onPositionSaved;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;

            _errorTimer = new Timer();
            _errorTimer.Interval = ErrorShowMs;
            _errorTimer.Tick += delegate
            {
                _errorTimer.Stop();
                // 先通知呼叫端：有錄音在等待重送時，它會改顯示等待重送的膠囊，這時就不收起
                string expired = _errorText;
                Action handler = ErrorExpired;
                if (handler != null) handler();
                if (_errorText != expired || _errorTimer.Enabled) return;
                _errorText = "";
                Hide();
            };

            _followTimer = new Timer();
            _followTimer.Interval = FollowDelayMs;
            _followTimer.Tick += delegate
            {
                _followTimer.Stop();
                FollowForeground();
            };
            _foregroundProc = OnForegroundChanged;

            MouseDown += OnCapsuleMouseDown;
            MouseMove += OnCapsuleMouseMove;
            MouseUp += OnCapsuleMouseUp;
            MouseCaptureChanged += OnCapsuleCaptureChanged;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        // 位置以「上方計時膠囊的左上角」為準，所以單次、即時、錯誤三種版型切換時，計時膠囊都停在同一個地方。
        // 設定檔存的是相對位置（relX、relY，0～1，見 AnchorRange），小於 0 表示用預設位置。
        // 從隱藏到顯示時決定螢幕：目前焦點視窗所在的螢幕；顯示中換版型不換螢幕，膠囊不會跳走。
        // 顯示中使用者把焦點切到另一個螢幕上的視窗時，膠囊跟過去（見 FollowForeground）
        public void PositionAt(double relX, double relY, bool realtime)
        {
            _isRealtime = realtime;
            _relX = relX;
            _relY = relY;
            if (!Visible || _area.IsEmpty) _area = ForegroundWorkingArea();
            PlaceOnArea();
        }

        private void PlaceOnArea()
        {
            _anchor = _relX < 0 || _relY < 0
                ? DefaultAnchor(_area, ScaleAt(Center(_area)))
                : FromRelative(_relX, _relY, _area, ScaleAt(Center(_area)));
        }

        // 沒有焦點視窗時（剛解鎖、焦點切換中）改用滑鼠所在的螢幕，比固定用主螢幕更接近使用者正在看的地方
        private static Rectangle ForegroundWorkingArea()
        {
            IntPtr fg = GetForegroundWindow();
            return (fg == IntPtr.Zero ? Screen.FromPoint(Cursor.Position) : Screen.FromHandle(fg)).WorkingArea;
        }

        // 只在膠囊顯示時監聽焦點變化，收起時就解除，平常不多花任何資源
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible)
            {
                if (_foregroundHook == IntPtr.Zero)
                {
                    // OUTOFCONTEXT：回呼經由這個執行緒（UI）的訊息迴圈送來，不會注入其他程式
                    _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                        _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT);
                }
            }
            else
            {
                StopFollowing();
            }
        }

        private void StopFollowing()
        {
            _followTimer.Stop();
            if (_foregroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }
        }

        private void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != OBJID_WINDOW || !Visible) return;
            // 每次焦點變化都重新計時，連續切換時只處理最後一次
            _followTimer.Stop();
            _followTimer.Start();
        }

        // 焦點停在另一個螢幕的視窗上：膠囊以同樣的相對位置搬到那個螢幕。拖曳中不搬，以使用者手上的位置為準
        private void FollowForeground()
        {
            if (!Visible || _dragging || _area.IsEmpty) return;
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || IsShellWindow(ClassNameOf(fg))) return;
            Rectangle area = Screen.FromHandle(fg).WorkingArea;
            if (area == _area) return;
            _area = area;
            PlaceOnArea();
            RenderFrame();
        }

        private static string ClassNameOf(IntPtr hwnd)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder(256);
            return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        // 不算「使用者選了要打字的視窗」的系統介面：工作列、桌面、Alt+Tab 切換畫面、開始功能表與搜尋、通知中心等。
        // 這些視窗拿到焦點時膠囊不動（例如按住 Alt+Tab 停在切換畫面時，或點另一個螢幕的工作列時）
        internal static bool IsShellWindow(string className)
        {
            switch (className)
            {
                case "Shell_TrayWnd":                  // 主螢幕工作列
                case "Shell_SecondaryTrayWnd":         // 其他螢幕的工作列
                case "Progman":                        // 桌面
                case "WorkerW":                        // 桌面（換桌布後的那一層）
                case "MultitaskingViewFrame":          // Windows 10 的 Alt+Tab
                case "XamlExplorerHostIslandWindow":   // Windows 11 的 Alt+Tab、工作檢視
                case "ForegroundStaging":              // 切換視窗過程中的暫存視窗
                case "Windows.UI.Core.CoreWindow":     // 開始功能表、搜尋、通知中心、快速設定
                case "NotifyIconOverflowWindow":       // 系統匣展開的隱藏圖示
                case "TopLevelWindowForOverflowXamlIsland": // Windows 11 的系統匣展開
                    return true;
                default:
                    return false;
            }
        }

        private static Point Center(Rectangle r)
        {
            return new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        }

        // 該點所在螢幕的縮放比例。各螢幕縮放不同時，膠囊拖到哪個螢幕就用那個螢幕的比例畫
        private static float ScaleAt(Point p)
        {
            try
            {
                POINT pt;
                pt.X = p.X;
                pt.Y = p.Y;
                uint dx, dy;
                if (GetDpiForMonitor(MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST), MDT_EFFECTIVE_DPI, out dx, out dy) == 0 && dx >= 96)
                {
                    return dx / 96.0f;
                }
            }
            catch
            {
            }
            return 1f;
        }

        // 預設：工作區水平置中；以最高的即時版型貼齊底部留白，兩種模式的計時膠囊位置相同
        internal static Point DefaultAnchor(Rectangle wa, float scale)
        {
            int tabW = (int)Math.Round(SingleW * scale);
            int x = wa.Left + (wa.Width - tabW) / 2;
            int y = wa.Bottom - (int)Math.Round((RealtimeH + BottomMargin) * scale);
            return new Point(x, y);
        }

        // 計時膠囊左上角可放的範圍：每種版型都完整留在工作區內。最寬的即時版型以計時膠囊置中，左右各多出一截；
        // 最高的也是即時版型，從計時膠囊頂端往下延伸。相對位置 0 是範圍的左（上）緣、1 是右（下）緣，
        // 所以換到大小、縮放不同的螢幕時，貼邊的還是貼邊、置中的還是置中
        internal static Rectangle AnchorRange(Rectangle wa, float scale)
        {
            int side = (int)Math.Round((RealtimeW - SingleW) / 2f * scale);
            int w = wa.Width - 2 * side - (int)Math.Round(SingleW * scale);
            int h = wa.Height - (int)Math.Round(RealtimeH * scale);
            return new Rectangle(wa.Left + side, wa.Top, Math.Max(0, w), Math.Max(0, h));
        }

        internal static Point FromRelative(double relX, double relY, Rectangle wa, float scale)
        {
            Rectangle r = AnchorRange(wa, scale);
            return new Point(
                r.Left + (int)Math.Round(Clamp01(relX) * r.Width),
                r.Top + (int)Math.Round(Clamp01(relY) * r.Height));
        }

        // 拖出範圍外的放開位置會收回範圍內，下次顯示時整個膠囊都在螢幕上
        internal static void ToRelative(Point anchor, Rectangle wa, float scale, out double relX, out double relY)
        {
            Rectangle r = AnchorRange(wa, scale);
            relX = r.Width > 0 ? Clamp01((anchor.X - r.Left) / (double)r.Width) : 0.5;
            relY = r.Height > 0 ? Clamp01((anchor.Y - r.Top) / (double)r.Height) : 0.5;
        }

        private static double Clamp01(double v)
        {
            return v < 0 ? 0 : (v > 1 ? 1 : v);
        }

        // 恢復預設位置；顯示中就在目前的螢幕立刻移過去
        public void ResetPosition()
        {
            _relX = -1;
            _relY = -1;
            if (!Visible || _area.IsEmpty) return;
            PlaceOnArea();
            RenderFrame();
        }

        // 目前版型的本體邏輯尺寸，以及計時膠囊左緣相對於本體左緣的距離
        // 即時模式只有在有預覽文字時才接上下方的文字膠囊；定稿貼出去、預覽清空後就回到單獨的計時膠囊
        private bool ShowsPreview
        {
            get { return _isRealtime && string.IsNullOrEmpty(_errorText) && !string.IsNullOrWhiteSpace(_previewText); }
        }

        private void GetLayout(out int w, out int h, out float tabOffsetX)
        {
            if (!string.IsNullOrEmpty(_errorText))
            {
                w = ErrorW;
                h = ErrorH;
            }
            else if (ShowsPreview)
            {
                w = RealtimeW;
                h = RealtimeH;
            }
            else
            {
                w = SingleW;
                h = SingleH;
            }
            tabOffsetX = (w - SingleW) / 2f;
        }

        // 錄音結束、等待結果：保留目前版型（即時模式的預覽文字照常更新），計時格改顯示「處理中」
        public void ShowProcessing()
        {
            _processing = true;
            if (Visible) RenderFrame();
        }

        public void ShowListening(bool realtime, double savedX, double savedY)
        {
            _processing = false;
            _errorTimer.Stop();
            _errorText = "";
            _elapsedSeconds = 0;
            _previewText = "";
            for (int i = 0; i < _bars.Length; i++) _bars[i] = 0.15f;

            PositionAt(savedX, savedY, realtime);
            if (!Visible) Show();
            RenderFrame();
        }

        // 最新的音量放在正中間兩條，舊的左右對稱往外推，波動從中間往兩側擴散
        internal static void PushLevelFromCenter(float[] bars, float level)
        {
            int n = bars.Length;
            int half = n / 2;
            for (int i = 0; i < half - 1; i++)
            {
                bars[i] = bars[i + 1];
                bars[n - 1 - i] = bars[n - 2 - i];
            }
            // 條數固定為偶數（6），正中間是 half - 1 與 half 兩條
            bars[half - 1] = level;
            bars[half] = level;
        }

        public void UpdateTimerAndLevel(int seconds, double rms)
        {
            _elapsedSeconds = seconds;
            // 比例與網頁版音量條相同；0.12 是安靜時仍留一點高度，讓音量條看得出在運作
            float norm = (float)Math.Max(0.12, AudioCapture.RmsToMeterLevel(rms));
            PushLevelFromCenter(_bars, norm);
            if (Visible) RenderFrame();
        }

        public void UpdatePreviewText(string text)
        {
            _previewText = text ?? "";
            if (Visible) RenderFrame();
        }

        public void ShowError(string message, double savedX, double savedY)
        {
            ShowError(message, savedX, savedY, ErrorShowMs);
        }

        // showMs 小於等於 0：不自動消失，等呼叫端 HideCapsule 或下一次 ShowListening（等待重送時用）
        public void ShowError(string message, double savedX, double savedY, int showMs)
        {
            _errorTimer.Stop();
            _processing = false;
            _errorText = message ?? "發生錯誤";
            PositionAt(savedX, savedY, false);
            if (!Visible) Show();
            RenderFrame();
            if (showMs > 0)
            {
                _errorTimer.Interval = showMs;
                _errorTimer.Start();
            }
        }

        public void HideCapsule()
        {
            _errorTimer.Stop();
            _processing = false;
            _errorText = "";
            Hide();
        }


        // 點一下（按下後沒有拖曳就放開）；拖曳不會觸發
        public event Action Clicked;

        // 有時限的錯誤訊息時間到、即將收起膠囊時觸發
        public event Action ErrorExpired;

        // 與 Win32 DragDetect 相同的規則：任一方向移動超過系統拖曳距離（SM_CXDRAG／SM_CYDRAG）才算拖曳
        internal static bool ExceedsDragThreshold(int dx, int dy, Size dragSize)
        {
            return Math.Abs(dx) > dragSize.Width || Math.Abs(dy) > dragSize.Height;
        }

        private void OnCapsuleMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragMoved = false;
            _dragStartScreen = Control.MousePosition;
            _dragStartAnchor = _anchor;
        }

        private void OnCapsuleMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point cur = Control.MousePosition;
            int dx = cur.X - _dragStartScreen.X;
            int dy = cur.Y - _dragStartScreen.Y;
            // 超過門檻前膠囊不動；一旦超過就算拖曳，之後就算移回原點放開也不會變成點擊
            if (!_dragMoved && !ExceedsDragThreshold(dx, dy, SystemInformation.DragSize)) return;
            _dragMoved = true;
            _anchor = new Point(_dragStartAnchor.X + dx, _dragStartAnchor.Y + dy);
            RenderFrame();
        }

        private void OnCapsuleMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            EndPointerGesture(true);
        }

        // 按住期間被切走（例如 Alt+Tab）而收不到放開：已拖曳的照樣存位置，沒拖曳的不當成點擊
        // 正常放開時 WinForms 也會釋放 capture；延到訊息佇列之後再判斷，確保放開事件先處理，點擊不會被吃掉
        private void OnCapsuleCaptureChanged(object sender, EventArgs e)
        {
            if (!_dragging || Capture || !IsHandleCreated) return;
            BeginInvoke((Action)delegate
            {
                if (_dragging && !Capture) EndPointerGesture(false);
            });
        }

        private void EndPointerGesture(bool released)
        {
            if (!_dragging) return;
            _dragging = false;
            if (_dragMoved)
            {
                // 放開時計時膠囊中心所在的螢幕就是新的螢幕，位置換算成那個螢幕上的相對位置
                _area = Screen.FromPoint(TabCenter()).WorkingArea;
                double relX, relY;
                ToRelative(_anchor, _area, ScaleAt(Center(_area)), out relX, out relY);
                _relX = relX;
                _relY = relY;
                if (_onPositionSaved != null) _onPositionSaved(relX, relY);
                return;
            }
            Action clicked = Clicked;
            if (released && clicked != null) clicked();
        }

        // 計時膠囊中心；拖曳中依這一點換用所在螢幕的縮放（半個膠囊寬以 1 倍估算，只用來判斷在哪個螢幕）
        private Point TabCenter()
        {
            return new Point(_anchor.X + SingleW / 2, _anchor.Y + SingleH / 2);
        }

        private void RenderFrame()
        {
            if (!IsHandleCreated) return;

            float scale = ScaleAt(TabCenter());
            bool hasError = !string.IsNullOrEmpty(_errorText);
            bool realtimeLayout = ShowsPreview;
            int logicalW, logicalH;
            float tabOffsetX;
            GetLayout(out logicalW, out logicalH, out tabOffsetX);
            int w = Math.Max(1, (int)Math.Round(logicalW * scale));
            int h = Math.Max(1, (int)Math.Round(logicalH * scale));
            int pad = (int)Math.Round(CapsuleRenderer.ShadowPad * scale);
            int totalW = w + 2 * pad;
            int totalH = h + 2 * pad;
            // 視窗 = 計時膠囊位置 − 本體內的偏移 − 陰影邊距。位置、大小、內容交給 UpdateLayeredWindow 一次換掉：
            // 先設 Location 再畫的話，版型變寬（例如即時模式接上預覽）時舊畫面會先往左移一下才換成新的，看起來會閃
            Point origin = new Point(_anchor.X - (int)Math.Round(tabOffsetX * scale) - pad, _anchor.Y - pad);

            string layout = hasError ? "error" : (realtimeLayout ? "realtime" : "single");
            Bitmap bg = GetBackground(layout, w, h, pad, scale);

            using (Bitmap bmp = new Bitmap(totalW, totalH, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(bg, 0, 0);
                g.CompositingMode = CompositingMode.SourceOver;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                if (hasError)
                {
                    DrawErrorText(g, pad, pad, w, h, scale);
                }
                else if (realtimeLayout)
                {
                    DrawRealtimeContent(g, pad, pad, w, h, scale);
                }
                else
                {
                    DrawTimerAndBars(g, pad, pad, w, pad + h / 2f, scale);
                }

                ApplyBitmap(bmp, origin);
            }
        }

        // 浮凸外框與內凹區只在尺寸或版型改變時重算，計時與音量條每次直接疊在快取上
        private Bitmap GetBackground(string layout, int w, int h, int pad, float scale)
        {
            string key = layout + "|" + w + "x" + h + "|" + scale.ToString("0.###");
            if (_bgCache != null && _bgKey == key) return _bgCache;
            Bitmap rendered = BuildBackground(layout == "realtime", w, h, pad, scale);
            if (_bgCache != null) _bgCache.Dispose();
            _bgCache = rendered;
            _bgKey = key;
            return _bgCache;
        }

        // 浮凸外框、內凹區與陰影；w、h 為本體的裝置像素大小，四周各留 pad 給陰影
        internal static Bitmap BuildBackground(bool realtime, int w, int h, int pad, float scale)
        {
            float r = Radius * scale;
            float rim = Rim * scale;
            GraphicsPath frame;
            GraphicsPath well;
            RectangleF topBox = new RectangleF(pad, pad, w, h);
            RectangleF bottomBox = topBox;

            if (realtime)
            {
                // 上方計時膠囊與下方文字膠囊融合成一條路徑，接合處是凹弧；內凹區是同一條路徑往內縮 rim
                float cx = pad + w / 2f;
                float topHalf = SingleW * scale / 2f;
                float botTop = pad + RtBotTop * scale;
                float botBottom = pad + h;
                float botHalf = w / 2f;
                float fr = FilletR * scale;
                frame = CapsuleRenderer.CreateFusedPath(cx, pad, topHalf, r, botTop, botBottom, botHalf, r, fr);
                well = CapsuleRenderer.CreateFusedPath(cx, pad + rim, topHalf - rim, r - rim,
                    botTop + rim, botBottom - rim, botHalf - rim, r - rim, fr + rim);
                // 頂部反光與單獨的計時膠囊相同（有沒有預覽看起來都一樣），底部回光與單獨膠囊的底部相同，只是寬度跟著文字膠囊
                topBox = new RectangleF(cx - topHalf, pad, topHalf * 2f, SingleH * scale);
                bottomBox = new RectangleF(pad, botTop, w, botBottom - botTop);
            }
            else
            {
                RoundRect body = new RoundRect(pad, pad, w, h, r);
                frame = CapsuleRenderer.CreatePath(body);
                well = CapsuleRenderer.CreatePath(body.Inset(rim));
            }

            using (frame)
            using (well)
            {
                return CapsuleRenderer.Render(w + 2 * pad, h + 2 * pad, scale, frame, well, topBox, bottomBox, Bg);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _errorTimer.Dispose();
                StopFollowing();
                _followTimer.Dispose();
                if (_bgCache != null)
                {
                    _bgCache.Dispose();
                    _bgCache = null;
                }
            }
            base.Dispose(disposing);
        }

        private static Font CreateTextFont(float scale)
        {
            return new Font("Microsoft YaHei", TextPx * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        // 讓字面（不是行框）的垂直中心落在 centerY；以中文字的字面高度為準，所有文字共用
        private static void DrawInkCentered(Graphics g, string text, Font font, Brush brush, float x, float width,
            float centerY, float scale, StringFormat sf)
        {
            EnsureMetrics();
            float lineTop = centerY - (_textInkTop + _textInkBottom) / 2f * scale;
            g.DrawString(text, font, brush, new RectangleF(x, lineTop, width, font.GetHeight(g) * 1.5f), sf);
        }

        // 單行、超出寬度時以結尾省略號截斷（計時器、錯誤訊息）
        private static StringFormat CreateLineFormat(StringAlignment align)
        {
            StringFormat sf = new StringFormat(StringFormatFlags.NoWrap);
            sf.Alignment = align;
            sf.LineAlignment = StringAlignment.Near;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            return sf;
        }

        // 預覽文字：量測與繪製共用同一個格式，FitTail 算出的寬度才會跟畫出來的一致
        internal static StringFormat CreatePreviewFormat()
        {
            StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone();
            sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
            sf.Alignment = StringAlignment.Near;
            sf.LineAlignment = StringAlignment.Near;
            sf.Trimming = StringTrimming.None;
            return sf;
        }

        // 錯誤短句在 1 倍比例下能否完整放進錯誤膠囊（不被省略號截斷），給測試檢查 DictError 的所有句子
        internal static bool ErrorTextFits(Graphics g, string text)
        {
            float width = ErrorW - 2f * (Rim + TextPadX);
            using (Font font = CreateTextFont(1f))
            using (StringFormat sf = CreatePreviewFormat())
            {
                return g.MeasureString(text, font, PointF.Empty, sf).Width <= width;
            }
        }

        private void DrawErrorText(Graphics g, float x, float y, int w, int h, float scale)
        {
            float inset = (Rim + TextPadX) * scale;
            using (Font font = CreateTextFont(scale))
            using (SolidBrush textBrush = new SolidBrush(ErrorText))
            using (StringFormat sf = CreateLineFormat(StringAlignment.Center))
            {
                DrawInkCentered(g, _errorText, font, textBrush, x + inset, w - 2f * inset, y + h / 2f, scale, sf);
            }
        }

        private void DrawRealtimeContent(Graphics g, float x, float y, int w, int h, float scale)
        {
            float topW = SingleW * scale;
            float topX = x + (w - topW) / 2f;
            DrawTimerAndBars(g, topX, y, topW, y + SingleH * scale / 2f, scale);

            if (string.IsNullOrEmpty(_previewText)) return;
            float inset = (Rim + TextPadX) * scale;
            float width = w - 2f * inset;
            using (Font font = CreateTextFont(scale))
            using (SolidBrush textBrush = new SolidBrush(Theme.Text))
            using (StringFormat sf = CreatePreviewFormat())
            {
                string shown = FitTail(g, font, sf, _previewText, width);
                DrawInkCentered(g, shown, font, textBrush, x + inset, width, y + RtTextCenterY * scale, scale, sf);
            }
        }

        // 放得下就原樣（靠左）；放不下就保留最右邊的字，左邊換成「…」，新字進來時整行往左推
        internal static string FitTail(Graphics g, Font font, StringFormat sf, string text, float width)
        {
            if (MeasureWidth(g, font, sf, text) <= width) return text;

            const string ellipsis = "\u2026";
            // 二分搜尋能放下的最長結尾
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (MeasureWidth(g, font, sf, ellipsis + TailOf(text, mid)) <= width) lo = mid;
                else hi = mid - 1;
            }
            return ellipsis + TailOf(text, lo);
        }

        // 結尾 count 個字元；不從代理字組（emoji 等）的中間切開
        internal static string TailOf(string text, int count)
        {
            int start = text.Length - count;
            if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start])) start++;
            return text.Substring(Math.Min(start, text.Length));
        }

        internal static float MeasureWidth(Graphics g, Font font, StringFormat sf, string text)
        {
            return g.MeasureString(text, font, PointF.Empty, sf).Width;
        }

        // centerY：計時字面與音量條共用的垂直中心
        private void DrawTimerAndBars(Graphics g, float x, float y, float w, float centerY, float scale)
        {
            if (_processing)
            {
                // 處理中沒有計時與音量可看，整格改成置中的「處理中」，和錄音中一眼就分得出來
                using (Font font = CreateTextFont(scale))
                using (SolidBrush textBrush = new SolidBrush(Theme.Text))
                using (StringFormat sf = CreateLineFormat(StringAlignment.Center))
                {
                    DrawInkCentered(g, "處理中", font, textBrush, x, w, centerY, scale, sf);
                }
                return;
            }

            string clock = string.Format("{0}:{1:D2}", _elapsedSeconds / 60, _elapsedSeconds % 60);
            // 計時器與預覽文字同字型、同字級，並以同一個中文字的字面高度置中，兩者在各自膠囊中的行位置一致
            using (Font font = CreateTextFont(scale))
            using (SolidBrush textBrush = new SolidBrush(Theme.Text))
            using (StringFormat sf = CreateLineFormat(StringAlignment.Near))
            {
                DrawInkCentered(g, clock, font, textBrush, x + 22f * scale, 56f * scale, centerY, scale, sf);
            }

            float barStartX = x + 84f * scale;
            float barW = 4f * scale;
            float gap = 4f * scale;
            float maxBarH = MaxBarH * scale;
            float cy = centerY;

            using (SolidBrush barBrush = new SolidBrush(Theme.Accent))
            {
                for (int i = 0; i < _bars.Length; i++)
                {
                    float bh = Math.Max(4f * scale, _bars[i] * maxBarH);
                    float bx = barStartX + i * (barW + gap);
                    float by = cy - bh / 2f;
                    using (GraphicsPath barPath = CreateRoundedRect(bx, by, barW, bh, barW / 2f))
                    {
                        g.FillPath(barBrush, barPath);
                    }
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
        {
            GraphicsPath path = new GraphicsPath();
            float d = r * 2f;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void ApplyBitmap(Bitmap bmp, Point origin)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;

            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);

                SIZE size = new SIZE();
                size.cx = bmp.Width;
                size.cy = bmp.Height;

                POINT topPos = new POINT();
                topPos.X = origin.X;
                topPos.Y = origin.Y;

                POINT srcPos = new POINT();
                srcPos.X = 0;
                srcPos.Y = 0;

                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.BlendOp = AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = AC_SRC_ALPHA;

                UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref srcPos, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
                if (hBitmap != IntPtr.Zero)
                {
                    SelectObject(memDc, oldBitmap);
                    DeleteObject(hBitmap);
                }
                DeleteDC(memDc);
            }
        }
    }
}
