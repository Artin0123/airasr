using System;
using System.IO;
using System.Media;
using System.Threading;

namespace AirAsrClient
{
    // 開始與結束提示音：很短的正弦滑音，開始往上滑、結束往下滑（類似視訊會議開關麥克風）。
    // 參數與 client/sound-preview.ps1 的第 6 組「氣泡滑音」相同，要換聲音時先用那支腳本試聽
    public static class SoundCue
    {
        internal const int SweepLowHz = 420;
        internal const int SweepHighHz = 950;
        internal const int SweepMs = 75;
        internal const double DecayMs = 45;   // 音量衰減的時間常數，越小越短促
        internal const double Peak = 0.25;    // 峰值音量（0～1）

        private static readonly byte[] StartWav = BuildSweepWav(SweepLowHz, SweepHighHz, SweepMs);
        private static readonly byte[] EndWav = BuildSweepWav(SweepHighHz, SweepLowHz, SweepMs);

        public static void PlayStart(bool enabled)
        {
            if (!enabled) return;
            PlayAsync(StartWav);
        }

        public static void PlayEnd(bool enabled)
        {
            if (!enabled) return;
            PlayAsync(EndWav);
        }

        private static void PlayAsync(byte[] wav)
        {
            Thread t = new Thread(delegate()
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(wav))
                    using (SoundPlayer player = new SoundPlayer(ms))
                    {
                        player.PlaySync();
                    }
                }
                catch
                {
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // 頻率在 durationMs 內從 fromHz 線性滑到 toHz，音量指數衰減；頭 4 ms 淡入、尾 8 ms 淡出避免爆音，最後把峰值調到 Peak
        internal static byte[] BuildSweepWav(int fromHz, int toHz, int durationMs)
        {
            int sampleRate = AudioCapture.SampleRate;
            int samples = sampleRate * durationMs / 1000;
            int attack = sampleRate * 4 / 1000;
            int release = sampleRate * 8 / 1000;
            double[] wave = new double[samples];
            double phase = 0;
            double peak = 0;

            for (int i = 0; i < samples; i++)
            {
                double f = fromHz + (toHz - fromHz) * (i / (double)samples);
                phase += 2.0 * Math.PI * f / sampleRate;
                double env = Math.Exp(-(i * 1000.0 / sampleRate) / DecayMs);
                if (i < attack) env *= i / (double)attack;
                if (samples - i < release) env *= (samples - i) / (double)release;
                wave[i] = Math.Sin(phase) * env;
                peak = Math.Max(peak, Math.Abs(wave[i]));
            }

            double k = peak > 0 ? Peak / peak : 0;
            byte[] pcm = new byte[samples * 2];
            for (int i = 0; i < samples; i++)
            {
                short s = (short)Math.Round(wave[i] * k * 32767.0);
                pcm[i * 2] = (byte)(s & 0xFF);
                pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }

            return AudioCapture.WrapPcmAsWav(pcm);
        }
    }
}
