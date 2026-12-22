using System.Drawing;

namespace AirAsrClient
{
    // 設定視窗與膠囊共用的配色
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(15, 17, 21);
        public static readonly Color Surface = Color.FromArgb(22, 25, 34);
        public static readonly Color Surface2 = Color.FromArgb(30, 35, 48);
        public static readonly Color Border = Color.FromArgb(43, 50, 66);
        public static readonly Color Text = Color.FromArgb(230, 234, 242);
        public static readonly Color Muted = Color.FromArgb(149, 160, 181);
        public static readonly Color Accent = Color.FromArgb(79, 140, 255);
        public static readonly Color Danger = Color.FromArgb(239, 83, 80);
    }
}
