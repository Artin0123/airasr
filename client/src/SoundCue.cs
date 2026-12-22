using System;
using System.IO;
using System.Media;
using System.Threading;

namespace AirAsrClient
{
    public static class SoundCue
    {
        private static readonly byte[] StartWav = BuildToneWav(1046, 90);
        private static readonly byte[] EndWav = BuildToneWav(784, 90);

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

        private static byte[] BuildToneWav(int freqHz, int durationMs)
        {
            int sampleRate = AudioCapture.SampleRate;
            int samples = sampleRate * durationMs / 1000;
            byte[] pcm = new byte[samples * 2];
            int fadeSamples = sampleRate * 10 / 1000;

            for (int i = 0; i < samples; i++)
            {
                double env = 1.0;
                if (i < fadeSamples)
                {
                    env = i / (double)fadeSamples;
                }
                else if (i > samples - fadeSamples)
                {
                    env = (samples - i) / (double)fadeSamples;
                }

                double val = Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * 0.22 * env;
                short s = (short)(val * 32767.0);
                pcm[i * 2] = (byte)(s & 0xFF);
                pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }

            return AudioCapture.WrapPcmAsWav(pcm);
        }
    }
}
