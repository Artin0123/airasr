using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AirAsrClient
{
    public sealed class AudioCapture : IDisposable
    {
        public const int SampleRate = 16000;
        private const int Channels = 1;
        private const int BitsPerSample = 16;
        private const int BufferMs = 100;
        public const int ChunkMs = BufferMs;  // 每個 OnChunk 的長度

        // 與網頁版相同：錄音上限 60 秒，實際多錄 0.5 秒，讓計時器停在上限秒數一下再結束
        public const int MaxRecordSeconds = 60;
        public const int TailMs = 500;
        private const int BufferBytes = SampleRate * (BitsPerSample / 8) * Channels * BufferMs / 1000; // 3200 bytes
        private const int BufferCount = 4;

        private const int WAVE_MAPPER = -1;
        private const int CALLBACK_FUNCTION = 0x00030000;
        private const int MM_WIM_DATA = 0x3C0;

        private delegate void WaveInProc(IntPtr hwi, int uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr phwi, int uDeviceID, ref WAVEFORMATEX lpFormat, WaveInProc dwCallback, IntPtr dwInstance, int fdwOpen);

        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        private readonly object _lock = new object();
        private IntPtr _hWaveIn = IntPtr.Zero;
        private WaveInProc _callback;
        private IntPtr[] _headerPtrs;
        private GCHandle[] _bufferHandles;
        private byte[][] _buffers;
        private MemoryStream _pcmStream;
        private volatile bool _recording;
        private short _peakSample;

        public event Action<byte[], double> OnChunk;

        public void Start()
        {
            lock (_lock)
            {
                if (_recording) return;

                _pcmStream = new MemoryStream();
                _peakSample = 0;
                _callback = new WaveInProc(OnWaveInCallback);

                WAVEFORMATEX fmt = new WAVEFORMATEX();
                fmt.wFormatTag = 1; // PCM
                fmt.nChannels = Channels;
                fmt.nSamplesPerSec = SampleRate;
                fmt.wBitsPerSample = BitsPerSample;
                fmt.nBlockAlign = (ushort)(Channels * (BitsPerSample / 8));
                fmt.nAvgBytesPerSec = (uint)(SampleRate * fmt.nBlockAlign);
                fmt.cbSize = 0;

                int res = waveInOpen(out _hWaveIn, WAVE_MAPPER, ref fmt, _callback, IntPtr.Zero, CALLBACK_FUNCTION);
                if (res != 0 || _hWaveIn == IntPtr.Zero)
                {
                    throw new InvalidOperationException("無法開啟麥克風裝置 (waveInOpen=" + res + ")");
                }

                _headerPtrs = new IntPtr[BufferCount];
                _bufferHandles = new GCHandle[BufferCount];
                _buffers = new byte[BufferCount][];

                int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
                for (int i = 0; i < BufferCount; i++)
                {
                    _buffers[i] = new byte[BufferBytes];
                    _bufferHandles[i] = GCHandle.Alloc(_buffers[i], GCHandleType.Pinned);

                    WAVEHDR hdr = new WAVEHDR();
                    hdr.lpData = _bufferHandles[i].AddrOfPinnedObject();
                    hdr.dwBufferLength = (uint)BufferBytes;

                    _headerPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                    Marshal.StructureToPtr(hdr, _headerPtrs[i], false);

                    waveInPrepareHeader(_hWaveIn, _headerPtrs[i], hdrSize);
                    waveInAddBuffer(_hWaveIn, _headerPtrs[i], hdrSize);
                }

                _recording = true;
                waveInStart(_hWaveIn);
            }
        }

        private void OnWaveInCallback(IntPtr hwi, int uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (uMsg != MM_WIM_DATA || !_recording || dwParam1 == IntPtr.Zero)
            {
                return;
            }

            WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(dwParam1, typeof(WAVEHDR));
            int recorded = (int)hdr.dwBytesRecorded;

            if (recorded > 0 && hdr.lpData != IntPtr.Zero)
            {
                byte[] chunk = new byte[recorded];
                Marshal.Copy(hdr.lpData, chunk, 0, recorded);

                double sumSq = 0;
                int sampleCount = recorded / 2;
                for (int i = 0; i < sampleCount; i++)
                {
                    short sample = (short)(chunk[i * 2] | (chunk[i * 2 + 1] << 8));
                    short abs = sample == short.MinValue ? short.MaxValue : Math.Abs(sample);
                    if (abs > _peakSample) _peakSample = abs;
                    double norm = sample / 32768.0;
                    sumSq += norm * norm;
                }
                double rms = sampleCount > 0 ? Math.Sqrt(sumSq / sampleCount) : 0;

                lock (_lock)
                {
                    if (_recording && _pcmStream != null)
                    {
                        _pcmStream.Write(chunk, 0, chunk.Length);
                    }
                }

                Action<byte[], double> handler = OnChunk;
                if (handler != null)
                {
                    handler(chunk, rms);
                }
            }

            if (_recording && _hWaveIn != IntPtr.Zero)
            {
                try
                {
                    waveInAddBuffer(_hWaveIn, dwParam1, Marshal.SizeOf(typeof(WAVEHDR)));
                }
                catch
                {
                }
            }
        }

        public byte[] Stop(out double durationSeconds, out double peakDbFs)
        {
            IntPtr hWaveIn;
            lock (_lock)
            {
                _recording = false;
                hWaveIn = _hWaveIn;
                _hWaveIn = IntPtr.Zero;
            }

            if (hWaveIn != IntPtr.Zero)
            {
                try { waveInStop(hWaveIn); } catch { }
                try { waveInReset(hWaveIn); } catch { }
            }

            lock (_lock)
            {
                byte[] pcm = new byte[0];

                if (hWaveIn != IntPtr.Zero)
                {
                    int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
                    if (_headerPtrs != null)
                    {
                        for (int i = 0; i < _headerPtrs.Length; i++)
                        {
                            if (_headerPtrs[i] != IntPtr.Zero)
                            {
                                try { waveInUnprepareHeader(hWaveIn, _headerPtrs[i], hdrSize); } catch { }
                                Marshal.FreeHGlobal(_headerPtrs[i]);
                                _headerPtrs[i] = IntPtr.Zero;
                            }
                        }
                    }

                    if (_bufferHandles != null)
                    {
                        for (int i = 0; i < _bufferHandles.Length; i++)
                        {
                            if (_bufferHandles[i].IsAllocated)
                            {
                                _bufferHandles[i].Free();
                            }
                        }
                    }

                    try { waveInClose(hWaveIn); } catch { }
                }

                if (_pcmStream != null)
                {
                    pcm = _pcmStream.ToArray();
                    _pcmStream.Dispose();
                    _pcmStream = null;
                }

                durationSeconds = pcm.Length / (double)(SampleRate * 2);
                peakDbFs = _peakSample > 0 ? 20.0 * Math.Log10(_peakSample / 32768.0) : -120.0;
                return pcm;
            }
        }

        // 音量條高度比例，移植自網頁版 frontend/audio-wav.ts 的 rmsToMeterPercent：
        // 以分貝（對數）計算，-52 dB 到 -10 dB 對應 0 到 1，一般講話（約 -30 dB）大約在一半
        // 說話門檻：最大音量（peak）-60 dBFS。實測說話約 -19 ～ -30 dBFS、安靜時遠低於 -60（與 zenasr 相同）
        internal const double SpeechPeakDbFs = -60.0;
        private static readonly int SpeechPeakSample = (int)Math.Ceiling(32768.0 * Math.Pow(10, SpeechPeakDbFs / 20.0));

        // 這一段 PCM16 有沒有聲音：用最大值，不用平均，短促的字音不會被平均掉
        internal static bool IsVoiced(byte[] pcm)
        {
            if (pcm == null) return false;
            for (int i = 0; i + 1 < pcm.Length; i += 2)
            {
                int s = (short)(pcm[i] | (pcm[i + 1] << 8));
                if (s >= SpeechPeakSample || -s >= SpeechPeakSample) return true;
            }
            return false;
        }

        public static double RmsToMeterLevel(double rms)
        {
            if (double.IsNaN(rms) || double.IsInfinity(rms) || rms <= 0.001) return 0;
            double db = 20.0 * Math.Log10(rms);
            double normalized = (db + 52.0) / 42.0;
            return Math.Max(0.0, Math.Min(1.0, normalized));
        }

        public static byte[] WrapPcmAsWav(byte[] pcm)
        {
            using (MemoryStream ms = new MemoryStream(44 + pcm.Length))
            using (BinaryWriter bw = new BinaryWriter(ms, Encoding.ASCII))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + pcm.Length);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)Channels);
                bw.Write(SampleRate);
                bw.Write(SampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)BitsPerSample);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(pcm.Length);
                bw.Write(pcm);
                return ms.ToArray();
            }
        }

        public void Dispose()
        {
            double d;
            double p;
            Stop(out d, out p);
        }
    }
}
