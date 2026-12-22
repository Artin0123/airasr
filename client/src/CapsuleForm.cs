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
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        // 尺寸為邏輯像素，繪製時乘上 DPI 比例
        private const int SingleW = 142;
        private const int SingleH = 40;
        private const int RealtimeW = 480;
        private const int RealtimeH = 70;
        private const int ErrorW = 260;
        private const int ErrorH = SingleH;
        private const float Radius = 10f;
        private const int BottomMargin = 36;
        private const int ErrorShowMs = 5000;

        private static readonly Color Bg = Color.FromArgb(242, Theme.Surface);
        private static readonly Color Edge = Color.FromArgb(220, 56, 66, 86);
        private static readonly Color ErrorBg = Color.FromArgb(242, 34, 22, 26);
        private static readonly Color ErrorEdge = Color.FromArgb(220, Theme.Danger);
        private static readonly Color ErrorText = Color.FromArgb(255, 175, 172);

        private readonly Timer _errorTimer;
        private bool _isRealtime;
        private int _elapsedSeconds;
        private readonly float[] _bars = new float[6];
        private string _previewText = "";
        private string _errorText = "";
        private bool _dragging;
        private Point _dragStartScreen;
        private Point _dragStartLocation;
        private Action<int, int> _onPositionSaved;

        public CapsuleForm(Action<int, int> onPositionSaved)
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
                _errorText = "";
                Hide();
            };

            MouseDown += OnCapsuleMouseDown;
            MouseMove += OnCapsuleMouseMove;
            MouseUp += OnCapsuleMouseUp;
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

        private void PositionAt(int x, int y, int logicalW, int logicalH)
        {
            float scale = GetScale();
            int w = (int)Math.Round(logicalW * scale);
            int h = (int)Math.Round(logicalH * scale);

            if (x < 0 || y < 0)
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                x = wa.Left + (wa.Width - w) / 2;
                y = wa.Bottom - h - (int)Math.Round(BottomMargin * scale);
            }

            Location = new Point(x, y);
            Size = new Size(w, h);
        }

        public void PositionAt(int x, int y, bool realtime)
        {
            _isRealtime = realtime;
            PositionAt(x, y, realtime ? RealtimeW : SingleW, realtime ? RealtimeH : SingleH);
        }

        public void ShowListening(bool realtime, int savedX, int savedY)
        {
            _errorTimer.Stop();
            _errorText = "";
            _elapsedSeconds = 0;
            _previewText = "";
            for (int i = 0; i < _bars.Length; i++) _bars[i] = 0.15f;

            PositionAt(savedX, savedY, realtime);
            if (!Visible) Show();
            RenderFrame();
        }

        public void UpdateTimerAndLevel(int seconds, double rms)
        {
            _elapsedSeconds = seconds;
            float norm = (float)Math.Min(1.0, Math.Max(0.12, rms * 4.5));
            for (int i = 0; i < _bars.Length - 1; i++)
            {
                _bars[i] = _bars[i + 1];
            }
            _bars[_bars.Length - 1] = norm;
            if (Visible) RenderFrame();
        }

        public void UpdatePreviewText(string text)
        {
            _previewText = text ?? "";
            if (Visible) RenderFrame();
        }

        public void ShowError(string message, int savedX, int savedY)
        {
            _errorTimer.Stop();
            _errorText = message ?? "發生錯誤";
            _isRealtime = false;
            PositionAt(savedX, savedY, ErrorW, ErrorH);
            if (!Visible) Show();
            RenderFrame();
            _errorTimer.Start();
        }

        public void HideCapsule()
        {
            _errorTimer.Stop();
            _errorText = "";
            Hide();
        }

        private float GetScale()
        {
            try
            {
                if (IsHandleCreated)
                {
                    uint dpi = GetDpiForWindow(Handle);
                    if (dpi >= 96) return dpi / 96.0f;
                }
            }
            catch
            {
            }
            using (Graphics g = CreateGraphics())
            {
                return g.DpiX / 96.0f;
            }
        }

        private void OnCapsuleMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragStartScreen = Control.MousePosition;
            _dragStartLocation = Location;
        }

        private void OnCapsuleMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point cur = Control.MousePosition;
            int dx = cur.X - _dragStartScreen.X;
            int dy = cur.Y - _dragStartScreen.Y;
            Location = new Point(_dragStartLocation.X + dx, _dragStartLocation.Y + dy);
            RenderFrame();
        }

        private void OnCapsuleMouseUp(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            if (_onPositionSaved != null)
            {
                _onPositionSaved(Location.X, Location.Y);
            }
        }

        private void RenderFrame()
        {
            if (!IsHandleCreated) return;

            float scale = GetScale();
            bool hasError = !string.IsNullOrEmpty(_errorText);
            bool realtimeLayout = _isRealtime && !hasError;
            int logicalW = hasError ? ErrorW : (realtimeLayout ? RealtimeW : SingleW);
            int logicalH = hasError ? ErrorH : (realtimeLayout ? RealtimeH : SingleH);
            int w = Math.Max(1, (int)Math.Round(logicalW * scale));
            int h = Math.Max(1, (int)Math.Round(logicalH * scale));
            Size = new Size(w, h);

            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                if (!string.IsNullOrEmpty(_errorText))
                {
                    DrawErrorCapsule(g, w, h, scale);
                }
                else if (realtimeLayout)
                {
                    DrawRealtimeCapsule(g, w, h, scale);
                }
                else
                {
                    DrawSinglePill(g, 0, 0, w, h, scale);
                }

                ApplyBitmap(bmp);
            }
        }

        private void DrawErrorCapsule(Graphics g, int w, int h, float scale)
        {
            float r = Radius * scale;
            using (GraphicsPath path = CreateRoundedRect(0, 0, w - 1, h - 1, r))
            using (SolidBrush bg = new SolidBrush(ErrorBg))
            using (Pen border = new Pen(ErrorEdge, 1.2f * scale))
            using (Font font = new Font("Microsoft YaHei", 9.5f, FontStyle.Regular, GraphicsUnit.Point))
            using (SolidBrush textBrush = new SolidBrush(ErrorText))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
                StringFormat sf = new StringFormat();
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(_errorText, font, textBrush, new RectangleF(6 * scale, 2 * scale, w - 12 * scale, h - 4 * scale), sf);
            }
        }

        private void DrawSinglePill(Graphics g, float x, float y, float w, float h, float scale)
        {
            float r = Radius * scale;
            using (GraphicsPath path = CreateRoundedRect(x, y, w - 1, h - 1, r))
            using (SolidBrush bg = new SolidBrush(Bg))
            using (Pen border = new Pen(Edge, 1.2f * scale))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            DrawTimerAndBars(g, x, y, w, h, scale);
        }

        private void DrawRealtimeCapsule(Graphics g, int w, int h, float scale)
        {
            float topW = SingleW * scale;
            float topH = SingleH * scale;
            float topX = (w - topW) / 2f;
            float boxY = (SingleH - 2) * scale;
            float boxH = h - boxY - 1f;
            float r = Radius * scale;

            using (GraphicsPath boxPath = CreateRoundedRect(0, boxY, w - 1, boxH, r))
            using (GraphicsPath topPath = CreateRoundedRect(topX, 0, topW, topH, r))
            using (SolidBrush bg = new SolidBrush(Bg))
            using (Pen border = new Pen(Edge, 1.2f * scale))
            {
                g.FillPath(bg, boxPath);
                g.DrawPath(border, boxPath);
                g.FillPath(bg, topPath);
                g.DrawPath(border, topPath);

                // 連接處遮蓋內邊線
                g.FillRectangle(bg, topX + 2 * scale, boxY - 2 * scale, topW - 4 * scale, 5 * scale);
            }

            DrawTimerAndBars(g, topX, 0, topW, topH, scale);

            RectangleF textRect = new RectangleF(10f * scale, boxY + 2f * scale, w - 20f * scale, boxH - 4f * scale);
            using (Font font = new Font("Microsoft YaHei", 10f, FontStyle.Regular, GraphicsUnit.Point))
            using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(245, Theme.Text)))
            {
                SizeF measured = g.MeasureString(_previewText, font);
                StringFormat sf = new StringFormat(StringFormatFlags.NoWrap);
                sf.LineAlignment = StringAlignment.Center;
                sf.Alignment = measured.Width > textRect.Width ? StringAlignment.Far : StringAlignment.Near;
                g.SetClip(textRect);
                g.DrawString(_previewText, font, textBrush, textRect, sf);
                g.ResetClip();
            }
        }

        private void DrawTimerAndBars(Graphics g, float x, float y, float w, float h, float scale)
        {
            string clock = string.Format("{0}:{1:D2}", _elapsedSeconds / 60, _elapsedSeconds % 60);
            using (Font font = new Font("Consolas", 10.5f, FontStyle.Bold, GraphicsUnit.Point))
            using (SolidBrush textBrush = new SolidBrush(Theme.Text))
            {
                StringFormat sf = new StringFormat();
                sf.Alignment = StringAlignment.Near;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(clock, font, textBrush, new RectangleF(x + 14f * scale, y, 56f * scale, h), sf);
            }

            float barStartX = x + 76f * scale;
            float barW = 4f * scale;
            float gap = 4f * scale;
            float maxBarH = 20f * scale;
            float cy = y + h / 2f;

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

        private void ApplyBitmap(Bitmap bmp)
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
                topPos.X = Left;
                topPos.Y = Top;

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
