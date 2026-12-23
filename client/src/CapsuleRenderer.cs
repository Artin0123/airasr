using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AirAsrClient
{
    // 圓角矩形（裝置像素）
    internal struct RoundRect
    {
        public RectangleF Rect;
        public float Radius;

        public RoundRect(float x, float y, float w, float h, float r)
        {
            Rect = new RectangleF(x, y, w, h);
            Radius = r;
        }

        // 內縮並套用同心內圓角：inner = max(0, radius - inset)
        public RoundRect Inset(float d)
        {
            return new RoundRect(Rect.X + d, Rect.Y + d, Rect.Width - 2f * d, Rect.Height - 2f * d, Math.Max(0f, Radius - d));
        }
    }

    // 浮凸外框 + 內凹區的軟體合成器。
    // GDI+ 的 SetClip 不做反鋸齒，所以所有裁切都改用自行算出的 alpha 遮罩相乘，邊緣才不會有鋸齒。
    internal static class CapsuleRenderer
    {
        // 以下皆為邏輯像素，繪製時乘上 DPI 比例
        public const int ShadowPad = 16;      // 視窗四周預留給外陰影的空間
        public const float Radius = 10f;      // 外圓角
        public const float Rim = 4f;          // 浮凸邊框寬度

        private const float ParallaxX = 3f;   // 內凹光場的錯位
        private const float ParallaxY = 2f;

        // { dx, dy, blur, alpha }，語意同 CSS box-shadow
        private static readonly float[][] DropShadows =
        {
            new float[] { 0f, 5f, 10f, 0.445f },
            new float[] { 0f, 2f, 3f, 0.245f },
        };

        private static readonly float[][] InsetShadows =
        {
            new float[] { 2f, 3f, 5f, 0.634f },
            new float[] { 0f, 0.25f, 3f, 0.278f },
        };

        private static readonly Color Highlight = Color.FromArgb(242, 246, 252);
        private const float HighlightStrength = 0.55f; // 反光強度（相對於原始 CSS 數值）

        public static GraphicsPath CreatePath(RoundRect rr)
        {
            RectangleF b = rr.Rect;
            float r = Math.Min(rr.Radius, Math.Min(b.Width, b.Height) / 2f);
            GraphicsPath path = new GraphicsPath();
            if (r <= 0.01f)
            {
                path.AddRectangle(b);
                return path;
            }

            float d = r * 2f;
            path.AddArc(b.X, b.Y, d, d, 180, 90);
            path.AddArc(b.Right - d, b.Y, d, d, 270, 90);
            path.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
            path.AddArc(b.X, b.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // 即時模式的融合外形：上方膠囊與下方文字膠囊用兩道凹弧連成「一條」封閉路徑。
        // 外框、內凹區、陰影都從同一條路徑產生，沒有任何疊加的接縫。
        // 凹弧圓心在 (cx ± (topHalf + filletR), botTop - filletR)，分別與上方直邊、下方頂邊相切。
        // 內凹區用同一個函式、把每個尺寸往內縮 rim（凸角半徑 −rim、凹弧半徑 +rim），圓心不變，所以邊框寬度處處一致。
        public static GraphicsPath CreateFusedPath(float cx, float topY, float topHalf, float topR,
            float botTop, float botBottom, float botHalf, float botR, float filletR)
        {
            float fcy = botTop - filletR;           // 凹弧圓心 y
            float fcxR = cx + topHalf + filletR;    // 右凹弧圓心 x
            float fcxL = cx - topHalf - filletR;    // 左凹弧圓心 x
            float td = topR * 2f, bd = botR * 2f, fd = filletR * 2f;

            GraphicsPath p = new GraphicsPath();
            p.AddArc(cx - topHalf, topY, td, td, 180, 90);                          // 上方左上角
            p.AddArc(cx + topHalf - td, topY, td, td, 270, 90);                     // 上方右上角
            p.AddLine(cx + topHalf, topY + topR, cx + topHalf, fcy);                // 上方右直邊
            p.AddArc(fcxR - filletR, fcy - filletR, fd, fd, 180, -90);              // 右凹弧 → (fcxR, botTop)
            p.AddArc(cx + botHalf - bd, botTop, bd, bd, 270, 90);                   // 下方右上角
            p.AddArc(cx + botHalf - bd, botBottom - bd, bd, bd, 0, 90);             // 下方右下角
            p.AddArc(cx - botHalf, botBottom - bd, bd, bd, 90, 90);                 // 下方左下角
            p.AddArc(cx - botHalf, botTop, bd, bd, 180, 90);                        // 下方左上角
            p.AddArc(fcxL - filletR, fcy - filletR, fd, fd, 90, -90);               // 左凹弧 → (cx - topHalf, fcy)
            p.CloseFigure();                                                        // 上方左直邊
            return p;
        }

        // frame：外框形狀；well：內凹形狀；lightBox：CSS 光場的參考框（外形的外接矩形）。座標皆為裝置像素。
        public static Bitmap Render(int w, int h, float scale, GraphicsPath frame, GraphicsPath well, RectangleF lightBox, Color baseColor)
        {
            return Render(w, h, scale, frame, well, lightBox, lightBox, baseColor);
        }

        // 光場的兩個光源分別對齊兩個框：頂部的反光照 topBox 的上緣，底部的回光照 bottomBox 的下緣，畫在同一層。
        // 單獨的膠囊兩個框相同；即時模式的融合外形，頂部用上方計時膠囊的框（與單獨的計時膠囊一模一樣），
        // 底部用下方文字膠囊的框（與單獨膠囊的底部一樣），中間沒有第二道反光
        public static Bitmap Render(int w, int h, float scale, GraphicsPath frame, GraphicsPath well,
            RectangleF topBox, RectangleF bottomBox, Color baseColor)
        {
            float[] dst = new float[w * h * 4]; // 預乘 alpha，B G R A
            float[] frameMask = RenderMask(w, h, frame, 0f, 0f);
            float[] wellMask = RenderMask(w, h, well, 0f, 0f);

            // 1. 外陰影
            foreach (float[] s in DropShadows)
            {
                float[] m = RenderMask(w, h, frame, s[0] * scale, s[1] * scale);
                GaussianBlur(m, w, h, s[2] * scale / 2f);
                CompositeColor(dst, Color.Black, m, s[3], null);
            }

            // 2. 外框底色 + 亮面光暈
            CompositeColor(dst, baseColor, frameMask, 1f, null);
            CompositeLayer(dst, RenderHighlight(w, h, topBox, bottomBox, 0f, 0f), frameMask);

            // 3. 內凹區：同底色蓋掉外框光暈，再放上與外框 1:1 對齊、錯位後的光場
            CompositeColor(dst, baseColor, wellMask, 1f, null);
            CompositeLayer(dst, RenderHighlight(w, h, topBox, bottomBox, ParallaxX * scale, ParallaxY * scale), wellMask);

            // 4. 內陰影：位移後的內凹形狀之「外側」模糊，再限制在內凹區內
            foreach (float[] s in InsetShadows)
            {
                float[] m = RenderMask(w, h, well, s[0] * scale, s[1] * scale);
                for (int i = 0; i < m.Length; i++) m[i] = 1f - m[i];
                GaussianBlur(m, w, h, s[2] * scale / 2f);
                CompositeColor(dst, Color.Black, m, s[3], wellMask);
            }

            return ToBitmap(dst, w, h);
        }

        // 對應 CSS：
        // radial-gradient(92% 58% at 50% 8%, a.605 0%, a.254 35%, a.097 68%, 0 100%),
        // radial-gradient(76% 38% at 50% 96%, a.121 0%, 0 80%)
        // 內凹區的光場往 (dx, dy) 錯位
        // 底部回光相對於 CSS 的強度：CSS 原值在深色底上幾乎看不出來，加倍後「上亮、下微亮」才看得到。
        // 回光只在底部十來列，不會碰到上方計時膠囊與預覽框的接合處
        private const float BottomGlowAlpha = 2f;
        // 即時模式預覽框的底部回光往上多延伸一點（預覽框比單獨膠囊寬，原高度在大片平的底色上不明顯）；
        // 最高到離頂邊約 61 邏輯 px，仍在計時膠囊（48）以下
        private const float PreviewGlowHeight = 1.6f;

        private static int[] RenderHighlight(int w, int h, RectangleF topBox, RectangleF bottomBox, float dx, float dy)
        {
            topBox.Offset(dx, dy);
            bottomBox.Offset(dx, dy);
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    FillRadial(g, topBox, 0.92f, 0.58f, 0.5f, 0.08f,
                        new float[] { 0f, 0.35f, 0.68f, 1f },
                        new float[] { 0.605f, 0.254f, 0.097f, 0f });
                    // 底部回光；即時模式的預覽框（底部框與頂部框不同）高度另外加大
                    float glowHeight = bottomBox != topBox ? PreviewGlowHeight : 1f;
                    FillRadial(g, bottomBox, 0.76f, 0.38f * glowHeight, 0.5f, 0.96f,
                        new float[] { 0f, 0.8f, 1f },
                        new float[] { 0.121f * BottomGlowAlpha, 0f, 0f });
                }
                return ReadPixels(bmp);
            }
        }

        private static void FillRadial(Graphics g, RectangleF box, float rxPct, float ryPct, float cxPct, float cyPct, float[] stops, float[] alphas)
        {
            float rx = box.Width * rxPct;
            float ry = box.Height * ryPct;
            float cx = box.X + box.Width * cxPct;
            float cy = box.Y + box.Height * cyPct;
            if (rx < 1f || ry < 1f) return;

            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using (PathGradientBrush brush = new PathGradientBrush(p))
                {
                    brush.CenterPoint = new PointF(cx, cy);
                    SmoothFadeOut(ref stops, ref alphas);
                    int k = stops.Length;
                    ColorBlend cb = new ColorBlend(k);
                    // ColorBlend 的 0 是外緣、1 是中心，與 CSS 色標方向相反
                    for (int i = 0; i < k; i++)
                    {
                        int j = k - 1 - i;
                        int a = (int)Math.Round(Math.Max(0f, Math.Min(1f, alphas[j] * HighlightStrength)) * 255f);
                        cb.Colors[i] = Color.FromArgb(a, Highlight);
                        cb.Positions[i] = 1f - stops[j];
                    }
                    brush.InterpolationColors = cb;
                    g.FillPath(brush, p);
                }
            }
        }

        // CSS 的色標之間是直線，降到 0 的那一段在外緣會突然從「一路變暗」變成「完全不變」，眼睛會看成一條線
        // （即時模式融合外形的中間是一大片平的底色，上方反光的下緣就成了一道弧線）。
        // 把降到 0 的那一段換成三次曲線：起點斜率接上前一段、終點斜率 0，平順地淡出；其餘色標不變
        internal static void SmoothFadeOut(ref float[] stops, ref float[] alphas)
        {
            int n = stops.Length;
            int last = -1;
            for (int i = 1; i < n; i++)
            {
                if (alphas[i] <= 0f && alphas[i - 1] > 0f) { last = i; break; }
            }
            if (last < 0) return;

            float s0 = stops[last - 1], s1 = stops[last];
            float a0 = alphas[last - 1];
            float len = s1 - s0;
            if (len <= 0f) return;
            // 起點斜率：有前一段就接前一段，否則用這一段本來的直線斜率
            float slope = last >= 2
                ? (alphas[last - 1] - alphas[last - 2]) / Math.Max(1e-6f, stops[last - 1] - stops[last - 2])
                : -a0 / len;
            float m0 = slope * len;

            const int samples = 8;
            System.Collections.Generic.List<float> st = new System.Collections.Generic.List<float>();
            System.Collections.Generic.List<float> al = new System.Collections.Generic.List<float>();
            for (int i = 0; i < last; i++) { st.Add(stops[i]); al.Add(alphas[i]); }
            for (int j = 1; j < samples; j++)
            {
                float u = j / (float)samples;
                float h = (2 * u * u * u - 3 * u * u + 1) * a0 + (u * u * u - 2 * u * u + u) * m0;
                st.Add(s0 + len * u);
                al.Add(Math.Max(0f, h));
            }
            for (int i = last; i < n; i++) { st.Add(stops[i]); al.Add(alphas[i]); }
            stops = st.ToArray();
            alphas = al.ToArray();
        }
        private static float[] RenderMask(int w, int h, GraphicsPath path, float dx, float dy)
        {
            int[] px;
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (SolidBrush brush = new SolidBrush(Color.White))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    g.TranslateTransform(dx, dy);
                    g.FillPath(brush, path);
                }
                px = ReadPixels(bmp);
            }

            float[] m = new float[w * h];
            for (int i = 0; i < m.Length; i++) m[i] = ((px[i] >> 24) & 0xFF) / 255f;
            return m;
        }

        private static void CompositeColor(float[] dst, Color c, float[] coverage, float alpha, float[] clip)
        {
            float cb = c.B / 255f, cg = c.G / 255f, cr = c.R / 255f;
            int n = coverage.Length;
            for (int i = 0; i < n; i++)
            {
                float a = coverage[i] * alpha;
                if (clip != null) a *= clip[i];
                if (a <= 0f) continue;
                float inv = 1f - a;
                int o = i * 4;
                dst[o] = cb * a + dst[o] * inv;
                dst[o + 1] = cg * a + dst[o + 1] * inv;
                dst[o + 2] = cr * a + dst[o + 2] * inv;
                dst[o + 3] = a + dst[o + 3] * inv;
            }
        }

        private static void CompositeLayer(float[] dst, int[] layer, float[] mask)
        {
            for (int i = 0; i < layer.Length; i++)
            {
                int p = layer[i];
                float a = ((p >> 24) & 0xFF) / 255f * mask[i];
                if (a <= 0f) continue;
                float inv = 1f - a;
                int o = i * 4;
                dst[o] = (p & 0xFF) / 255f * a + dst[o] * inv;
                dst[o + 1] = ((p >> 8) & 0xFF) / 255f * a + dst[o + 1] * inv;
                dst[o + 2] = ((p >> 16) & 0xFF) / 255f * a + dst[o + 2] * inv;
                dst[o + 3] = a + dst[o + 3] * inv;
            }
        }

        private static Bitmap ToBitmap(float[] src, int w, int h)
        {
            int[] px = new int[w * h];
            for (int i = 0; i < px.Length; i++)
            {
                int o = i * 4;
                float a = src[o + 3];
                if (a <= 0.0005f) continue;
                int ia = ToByte(a);
                int b = ToByte(src[o] / a);
                int g = ToByte(src[o + 1] / a);
                int r = ToByte(src[o + 2] / a);
                px[i] = (ia << 24) | (r << 16) | (g << 8) | b;
            }

            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(px, 0, data.Scan0, px.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        private static int ToByte(float v)
        {
            int x = (int)Math.Round(v * 255f);
            return x < 0 ? 0 : (x > 255 ? 255 : x);
        }

        private static int[] ReadPixels(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            int[] px = new int[w * h];
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(data.Scan0, px, 0, px.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return px;
        }

        // 以三次 box blur 近似高斯模糊（CSS blur 半徑 B 對應 sigma = B / 2）
        private static void GaussianBlur(float[] m, int w, int h, float sigma)
        {
            if (sigma < 0.3f) return;
            float[] tmp = new float[m.Length];
            foreach (int size in BoxesForGauss(sigma, 3))
            {
                int r = (size - 1) / 2;
                if (r <= 0) continue;
                BoxBlurH(m, tmp, w, h, r);
                BoxBlurV(tmp, m, w, h, r);
            }
        }

        private static int[] BoxesForGauss(float sigma, int n)
        {
            double wIdeal = Math.Sqrt(12.0 * sigma * sigma / n + 1.0);
            int wl = (int)Math.Floor(wIdeal);
            if (wl % 2 == 0) wl--;
            int wu = wl + 2;
            double mIdeal = (12.0 * sigma * sigma - n * wl * wl - 4.0 * n * wl - 3.0 * n) / (-4.0 * wl - 4.0);
            int mCount = (int)Math.Round(mIdeal);
            int[] sizes = new int[n];
            for (int i = 0; i < n; i++) sizes[i] = i < mCount ? wl : wu;
            return sizes;
        }

        private static void BoxBlurH(float[] src, float[] dst, int w, int h, int r)
        {
            float norm = 1f / (2 * r + 1);
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                float acc = 0f;
                for (int k = -r; k <= r; k++) acc += src[row + Clamp(k, 0, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    dst[row + x] = acc * norm;
                    acc += src[row + Clamp(x + r + 1, 0, w - 1)] - src[row + Clamp(x - r, 0, w - 1)];
                }
            }
        }

        private static void BoxBlurV(float[] src, float[] dst, int w, int h, int r)
        {
            float norm = 1f / (2 * r + 1);
            for (int x = 0; x < w; x++)
            {
                float acc = 0f;
                for (int k = -r; k <= r; k++) acc += src[Clamp(k, 0, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = acc * norm;
                    acc += src[Clamp(y + r + 1, 0, h - 1) * w + x] - src[Clamp(y - r, 0, h - 1) * w + x];
                }
            }
        }

        private static int Clamp(int v, int lo, int hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }
    }
}
