using System;
using System.Collections.Generic;
using System.Text;

namespace AirAsrClient
{
    internal static class ClientTests
    {
        private static int _passed;
        private static int _failed;

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception(message);
            }
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception(string.Format("{0} (expected={1}, actual={2})", message, expected, actual));
            }
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("PASS: " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL: " + name + " -> " + ex.Message);
            }
        }

        private static int Main()
        {
            Run("PasteInjector.GetInputStructSize is 40 bytes on x64", delegate
            {
                AssertEqual(40, PasteInjector.GetInputStructSize(), "Win64 INPUT struct size must be 40 bytes");
            });

            Run("Providers.ParseVocab trims, deduplicates in order, and ignores blanks", delegate
            {
                List<string> terms = Providers.ParseVocab("  Groq \r\n\n  Mistral\nGroq\n  Gemini Live  ");
                AssertEqual(3, terms.Count, "term count");
                AssertEqual("Groq", terms[0], "first");
                AssertEqual("Mistral", terms[1], "second");
                AssertEqual("Gemini Live", terms[2], "third");
                AssertEqual(0, Providers.ParseVocab("   \r\n  ").Count, "blank input");
            });

            Run("Providers.MaskSecret masks both raw and URL-encoded secrets", delegate
            {
                string secret = "sk-abc+123/xyz=99";
                string encoded = Uri.EscapeDataString(secret);
                string input = "err key=" + secret + " url=" + encoded;
                string masked = Providers.MaskSecret(input, secret);
                Assert(!masked.Contains(secret), "raw secret must be masked");
                Assert(!masked.Contains(encoded), "encoded secret must be masked");
                AssertEqual("err key=*** url=***", masked, "masked output");
            });

            Run("Providers.GetSingleSource resolves groq/google/mistral case-insensitively", delegate
            {
                CloudSettings s = new CloudSettings();
                s.sources.single.groq.model = "whisper-large-v3";
                s.sources.single.google.model = "gemini-transcribe-1";
                s.sources.single.mistral.model = "voxtral-mini";

                AssertEqual("whisper-large-v3", Providers.GetSingleSource(s, "GROQ").model, "groq");
                AssertEqual("gemini-transcribe-1", Providers.GetSingleSource(s, "google").model, "google");
                AssertEqual("voxtral-mini", Providers.GetSingleSource(s, "Mistral").model, "mistral");
                Assert(Providers.GetSingleSource(s, "unknown") == null, "unknown should be null");
            });

            Run("CloudClient.EnsureSettingsDefaults fills all null nested objects", delegate
            {
                CloudSettings s = new CloudSettings();
                s.activeSingle = null;
                s.sources = null;
                s.polish = null;
                s.vocab = null;

                CloudClient.EnsureSettingsDefaults(s);
                Assert(s.activeSingle != null, "activeSingle");
                Assert(s.sources != null && s.sources.single != null && s.sources.realtime != null, "sources");
                Assert(s.sources.single.groq != null && s.sources.single.google != null && s.sources.single.mistral != null, "single providers");
                Assert(s.sources.realtime.google != null, "realtime google");
                Assert(s.polish != null && s.vocab != null && s.vocab.text != null, "polish & vocab");
            });

            Run("HotkeyManager parses combos, distinguishes right modifiers, and forbids Esc/Win", delegate
            {
                List<string> combo = HotkeyManager.ParseHotkey(" Right Ctrl + Shift + Right Ctrl ");
                AssertEqual(2, combo.Count, "combo count");
                AssertEqual("Right Ctrl", combo[0], "first key");
                AssertEqual("Shift", combo[1], "second key");

                AssertEqual("Right Ctrl", HotkeyManager.NormalizeKeyName(0x11, true), "right ctrl");
                AssertEqual("Left Ctrl", HotkeyManager.NormalizeKeyName(0x11, false), "left ctrl");
                AssertEqual("Right Shift", HotkeyManager.NormalizeKeyName(0x10, true), "right shift");
                AssertEqual("Right Alt", HotkeyManager.NormalizeKeyName(0x12, true), "right alt");

                AssertEqual("Win", HotkeyManager.NormalizeKeyName(0x5B, false), "LWin normalizes to Win");
                AssertEqual("Win", HotkeyManager.NormalizeKeyName(0x5C, false), "RWin normalizes to Win");
                Assert(HotkeyManager.IsForbiddenKey("Esc"), "Esc forbidden");
                Assert(HotkeyManager.IsForbiddenKey("Win"), "Win forbidden");
                Assert(HotkeyManager.IsForbiddenKey("LWin"), "LWin forbidden");
                Assert(HotkeyManager.IsForbiddenKey("RWin"), "RWin forbidden");
                Assert(!HotkeyManager.IsForbiddenKey("Right Ctrl"), "Right Ctrl allowed");
            });

            Run("AudioCapture.WrapPcmAsWav writes valid 44-byte 16kHz mono PCM16 WAV header", delegate
            {
                byte[] pcm = new byte[3200];
                byte[] wav = AudioCapture.WrapPcmAsWav(pcm);
                AssertEqual(44 + pcm.Length, wav.Length, "wav length");
                AssertEqual("RIFF", Encoding.ASCII.GetString(wav, 0, 4), "RIFF");
                AssertEqual("WAVE", Encoding.ASCII.GetString(wav, 8, 4), "WAVE");
                AssertEqual("fmt ", Encoding.ASCII.GetString(wav, 12, 4), "fmt");
                AssertEqual("data", Encoding.ASCII.GetString(wav, 36, 4), "data");
                AssertEqual(16000, BitConverter.ToInt32(wav, 24), "sample rate");
                AssertEqual((short)1, BitConverter.ToInt16(wav, 22), "channels");
                AssertEqual((short)16, BitConverter.ToInt16(wav, 34), "bits per sample");
                AssertEqual(pcm.Length, BitConverter.ToInt32(wav, 40), "data chunk size");
            });

            Run("LogStore.ComputeStats counts only transcript entries", delegate
            {
                List<LogEntry> entries = new List<LogEntry>();
                LogEntry t1 = new LogEntry();
                t1.type = "transcript";
                t1.chars = 12;
                t1.duration = 2.5;
                entries.Add(t1);

                LogEntry err = new LogEntry();
                err.type = "error";
                err.chars = 99;
                err.duration = 5.0;
                entries.Add(err);

                LogEntry t2 = new LogEntry();
                t2.type = "transcript";
                t2.chars = 8;
                t2.duration = 1.5;
                entries.Add(t2);

                LogStats stats = LogStore.ComputeStats(entries);
                AssertEqual(2, stats.count, "count");
                AssertEqual(20, stats.chars, "chars");
                AssertEqual(4.0, stats.duration, "duration");
            });

            Console.WriteLine(string.Format("Summary: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }
    }
}
