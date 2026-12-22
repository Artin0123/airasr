using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace AirAsrClient
{
    internal static class ClientTests
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        // 不讀實體鍵盤、時間固定，結果不受執行測試時按著的鍵影響
        private static HotkeyManager NewHotkey(string combo)
        {
            HotkeyManager hk = new HotkeyManager(IntPtr.Zero, combo);
            hk.IsKeyDown = delegate(int vk) { return true; };
            hk.Now = delegate { return 0; };
            return hk;
        }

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

            Run("Providers.ExtractUpstreamError matches cloud extractUpstreamError", delegate
            {
                AssertEqual("", Providers.ExtractUpstreamError("   "), "blank");
                AssertEqual("bad key", Providers.ExtractUpstreamError("{\"error\":\" bad key \"}"), "error string");
                AssertEqual("quota", Providers.ExtractUpstreamError("{\"error\":{\"message\":\"quota\"}}"), "error.message");
                AssertEqual("top", Providers.ExtractUpstreamError("{\"message\":\"top\"}"), "message");
                AssertEqual("d", Providers.ExtractUpstreamError("{\"detail\":\"d\"}"), "detail string");
                AssertEqual("field required", Providers.ExtractUpstreamError("{\"detail\":[{\"msg\":\"field required\"}]}"), "detail[0].msg");
                AssertEqual("arr", Providers.ExtractUpstreamError("[{\"error\":{\"message\":\"arr\"}}]"), "array first");
                AssertEqual("{\"foo\":1}", Providers.ExtractUpstreamError("{\"foo\":1}"), "unknown shape falls back to raw");
                AssertEqual("Bad Gateway", Providers.ExtractUpstreamError(" Bad Gateway "), "plain text");
                AssertEqual(2000, Providers.ExtractUpstreamError(new string('x', 2500)).Length, "fallback capped at 2000");
            });

            Run("Providers.HasExplicitLang uses exact match like cloud", delegate
            {
                Assert(!Providers.HasExplicitLang(null), "null");
                Assert(!Providers.HasExplicitLang(""), "empty");
                Assert(!Providers.HasExplicitLang("auto"), "auto");
                Assert(Providers.HasExplicitLang("zh"), "zh");
                Assert(Providers.HasExplicitLang("cmn-Hant-TW"), "cmn-Hant-TW");
            });

            Run("CloudSettings serializes variant only on google and drops updatedAt", delegate
            {
                System.Web.Script.Serialization.JavaScriptSerializer json =
                    new System.Web.Script.Serialization.JavaScriptSerializer();
                string old = "{\"updatedAt\":123,\"sources\":{\"single\":{" +
                    "\"groq\":{\"endpoint\":\"e\",\"key\":\"k\",\"model\":\"m\",\"lang\":\"zh\",\"variant\":\"verbatim\"}," +
                    "\"google\":{\"endpoint\":\"e\",\"key\":\"k\",\"model\":\"m\",\"lang\":\"auto\",\"variant\":\"smart\"}}}}";
                CloudSettings s = json.Deserialize<CloudSettings>(old);
                AssertEqual("zh", s.sources.single.groq.lang, "groq lang");
                AssertEqual("smart", s.sources.single.google.variant, "google variant");

                string round = json.Serialize(s);
                Assert(!round.Contains("updatedAt"), "updatedAt removed");
                int variantCount = round.Split(new string[] { "\"variant\"" }, StringSplitOptions.None).Length - 1;
                AssertEqual(1, variantCount, "variant appears once (google only)");
            });

            Run("CloudClient.EnsureSettingsDefaults fills all null nested objects", delegate
            {
                CloudSettings s = new CloudSettings();
                s.sources = null;
                s.polish = null;
                s.vocab = null;

                CloudClient.EnsureSettingsDefaults(s);
                Assert(s.sources != null && s.sources.single != null && s.sources.realtime != null, "sources");
                Assert(s.sources.single.groq != null && s.sources.single.google != null && s.sources.single.mistral != null, "single providers");
                Assert(s.sources.realtime.google != null, "realtime google");
                Assert(s.polish != null && s.vocab != null && s.vocab.text != null, "polish & vocab");
            });

            Run("HotkeyManager parses combos and distinguishes right modifiers", delegate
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
            });

            Run("HotkeyManager triggers a solo modifier on release only when pressed alone", delegate
            {
                HotkeyManager hk = NewHotkey("Right Ctrl");
                int fired = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };

                hk.HandleKey("Right Ctrl", 0xA3, false);
                AssertEqual(0, fired, "not on press");
                hk.HandleKey("Right Ctrl", 0xA3, true);
                AssertEqual(1, fired, "on release");

                hk.HandleKey("Right Ctrl", 0xA3, false);
                hk.HandleKey("C", 0x43, false);
                hk.HandleKey("C", 0x43, true);
                hk.HandleKey("Right Ctrl", 0xA3, true);
                AssertEqual(1, fired, "Right Ctrl + C must not trigger");

                hk.HandleKey("Left Shift", 0xA0, false);
                hk.HandleKey("Right Ctrl", 0xA3, false);
                hk.HandleKey("Right Ctrl", 0xA3, true);
                hk.HandleKey("Left Shift", 0xA0, true);
                AssertEqual(1, fired, "pressed while another key held must not trigger");

                hk.HandleKey("Left Ctrl", 0xA2, false);
                hk.HandleKey("Left Ctrl", 0xA2, true);
                AssertEqual(1, fired, "Left Ctrl must not trigger a Right Ctrl hotkey");
            });

            Run("HotkeyManager triggers a combo once on press, only with the configured side", delegate
            {
                HotkeyManager hk = NewHotkey("Left Ctrl + F9");
                int fired = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };
                hk.HandleKey("Left Ctrl", 0xA2, false);
                hk.HandleKey("F9", 0x78, false);
                hk.HandleKey("F9", 0x78, false); // 自動重複
                AssertEqual(1, fired, "fires once");
                hk.HandleKey("F9", 0x78, true);
                hk.HandleKey("Left Ctrl", 0xA2, true);
                AssertEqual(1, fired, "release does not fire again");

                hk.HandleKey("Right Ctrl", 0xA3, false);
                hk.HandleKey("F9", 0x78, false);
                hk.HandleKey("F9", 0x78, true);
                hk.HandleKey("Right Ctrl", 0xA3, true);
                AssertEqual(1, fired, "Right Ctrl + F9 must not trigger Left Ctrl + F9");
            });

            Run("HotkeyManager drops keys whose release was missed", delegate
            {
                HotkeyManager hk = NewHotkey("Right Ctrl");
                HashSet<int> down = new HashSet<int>();
                int now = 0;
                hk.IsKeyDown = delegate(int vk) { return down.Contains(vk); };
                hk.Now = delegate { return now; };
                int fired = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };

                // 模擬 Ctrl+Alt+Del：按下有收到，放開沒收到
                down.Add(0xA2); hk.HandleKey("Left Ctrl", 0xA2, false);
                down.Add(0xA4); hk.HandleKey("Left Alt", 0xA4, false);
                down.Clear();

                now = 5000;
                down.Add(0xA3); hk.HandleKey("Right Ctrl", 0xA3, false);
                down.Clear(); hk.HandleKey("Right Ctrl", 0xA3, true);
                AssertEqual(1, fired, "stale Left Ctrl/Alt must not block the hotkey");
            });

            Run("HotkeyManager keeps a just-released key when events lag behind", delegate
            {
                HotkeyManager hk = NewHotkey("Left Ctrl + F9");
                HashSet<int> down = new HashSet<int>();
                int now = 0;
                hk.IsKeyDown = delegate(int vk) { return down.Contains(vk); };
                hk.Now = delegate { return now; };
                int fired = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };

                // 快速按完：處理到 F9 按下時，Ctrl 實際上已放開，但事件還沒處理到
                hk.HandleKey("Left Ctrl", 0xA2, false);
                now = 50;
                down.Add(0x78); hk.HandleKey("F9", 0x78, false);
                AssertEqual(1, fired, "recently pressed Ctrl must not be pruned");
            });

            Run("HotkeyManager keeps keys when the state query is unreliable", delegate
            {
                HotkeyManager hk = NewHotkey("Left Ctrl + F9");
                int now = 0;
                hk.IsKeyDown = delegate(int vk) { return false; }; // 例如管理員視窗在前景，查詢一律失敗
                hk.Now = delegate { return now; };
                int fired = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };
                hk.HandleKey("Left Ctrl", 0xA2, false);
                now = 5000;
                hk.HandleKey("F9", 0x78, false);
                AssertEqual(1, fired, "held Ctrl must not be pruned");
            });

            Run("HotkeyManager does not trigger while paused", delegate
            {
                HotkeyManager hk = NewHotkey("Right Ctrl");
                int fired = 0;
                int escaped = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };
                hk.OnEscapePressed += delegate { escaped++; };
                hk.Paused = true;
                hk.HandleKey("Right Ctrl", 0xA3, false);
                hk.HandleKey("Esc", 0x1B, false);
                hk.HandleKey("Esc", 0x1B, true);
                hk.Paused = false; // 錄製在放開前結束
                hk.HandleKey("Right Ctrl", 0xA3, true);
                AssertEqual(0, fired, "press during pause must not fire on later release");
                AssertEqual(0, escaped, "Esc during pause must not cancel");
            });

            Run("HotkeyManager reports Esc and disarms a held solo modifier", delegate
            {
                HotkeyManager hk = NewHotkey("Right Ctrl");
                int fired = 0;
                int escaped = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };
                hk.OnEscapePressed += delegate { escaped++; };
                hk.HandleKey("Esc", 0x1B, false);
                hk.HandleKey("Esc", 0x1B, true);
                AssertEqual(1, escaped, "Esc reported");

                hk.HandleKey("Right Ctrl", 0xA3, false);
                hk.HandleKey("Esc", 0x1B, false);
                hk.HandleKey("Esc", 0x1B, true);
                hk.HandleKey("Right Ctrl", 0xA3, true);
                AssertEqual(0, fired, "Esc while holding Right Ctrl must not trigger it");
            });

            Run("HotkeyManager.SetHotkey clears a pending solo press", delegate
            {
                HotkeyManager hk = NewHotkey("Right Ctrl");
                int fired = 0;
                hk.OnHotkeyTriggered += delegate { fired++; };
                hk.HandleKey("Right Ctrl", 0xA3, false);
                hk.SetHotkey("Right Ctrl");
                hk.HandleKey("Right Ctrl", 0xA3, true);
                AssertEqual(0, fired, "release after SetHotkey must not fire");
            });
            Run("HotkeyManager.IsTakenByOtherApp detects a combo registered elsewhere", delegate
            {
                List<string> combo = HotkeyManager.ParseHotkey("Left Ctrl + Left Shift + F9");
                Assert(!HotkeyManager.IsTakenByOtherApp(combo), "free before registration");
                Assert(RegisterHotKey(IntPtr.Zero, 1, 0x0002 | 0x0004, 0x78), "test registers Ctrl+Shift+F9");
                try
                {
                    Assert(HotkeyManager.IsTakenByOtherApp(combo), "taken while registered");
                    Assert(HotkeyManager.IsTakenByOtherApp(HotkeyManager.ParseHotkey("Right Ctrl + Right Shift + F9")),
                        "either side counts as the same registration");
                }
                finally
                {
                    UnregisterHotKey(IntPtr.Zero, 1);
                }
                Assert(!HotkeyManager.IsTakenByOtherApp(combo), "free after unregister");
                Assert(!HotkeyManager.IsTakenByOtherApp(HotkeyManager.ParseHotkey("Right Ctrl")), "solo modifier is not queried");
            });

            Run("HotkeyManager.FormatHotkey puts modifiers first in Ctrl, Alt, Shift order", delegate
            {
                AssertEqual("Right Ctrl + Left Shift + D",
                    HotkeyManager.FormatHotkey(new string[] { "D", "Left Shift", "Right Ctrl" }), "order");
                AssertEqual("Left Ctrl + Left Alt + F9",
                    HotkeyManager.FormatHotkey(new string[] { "F9", "Left Alt", "Left Ctrl" }), "alt after ctrl");
            });

            Run("HotkeyManager.Validate accepts standard combos and rejects the rest", delegate
            {
                string[] ok = { "Right Ctrl", "Left Ctrl", "Left Ctrl + D", "Right Ctrl + Left Shift + D", "Left Ctrl + Left Shift + D9",
                                "Left Ctrl + F9", "Left Alt + F9", "Left Shift + F9" };
                foreach (string s in ok)
                {
                    string err = HotkeyManager.Validate(HotkeyManager.ParseHotkey(s));
                    Assert(err == null, s + " should be allowed, got: " + err);
                }

                string[] bad = {
                    "Q + W",                        // 兩個一般鍵
                    "A", "Space", "Return",         // 單獨一般鍵
                    "F1", "F9", "F12", "F24",       // 單獨功能鍵也不行（按鍵會送到前景程式）
                    "Left Shift", "Right Alt",      // Shift 切輸入法、Alt 開選單
                    "Left Ctrl + Left Shift",       // 只有修飾鍵且不只一個
                    "Left Ctrl + Right Ctrl",       // 左右同鍵
                    "Win", "Win + H",               // Win 保留給系統
                    "Left Ctrl + Left Alt + D",     // AltGr
                    "Left Alt + D", "Left Shift + D", // Alt/Shift 只能配功能鍵
                    "Left Ctrl + Space",            // Ctrl 只能配字母、數字、功能鍵
                    "Left Ctrl + C", "Left Ctrl + D0", "Left Alt + F4", "Left Ctrl + Left Shift + T", // 保留組合
                    "Left Ctrl + Left Shift + Left Alt + D", // 超過 3 鍵
                    "Left Ctrl + D1", "Left Ctrl + D9", "Left Shift + F10", "Left Ctrl + Left Shift + V", // 分頁切換、右鍵選單、純文字貼上
                    "Ctrl + D", "Left Ctrl + 68", "left ctrl + D", // 鍵名必須和實際按鍵產生的一致
                };
                foreach (string s in bad)
                {
                    Assert(HotkeyManager.Validate(HotkeyManager.ParseHotkey(s)) != null, s + " should be rejected");
                }
            });

            Run("LocalStore.ResetInvalidHotkey resets only hotkeys that break the rules", delegate
            {
                LocalConfig cfg = new LocalConfig();
                cfg.hotkey = "Left Ctrl + Left Shift + D";
                Assert(!LocalStore.ResetInvalidHotkey(cfg), "valid hotkey kept");
                AssertEqual("Left Ctrl + Left Shift + D", cfg.hotkey, "unchanged");

                cfg.hotkey = "F9";
                Assert(LocalStore.ResetInvalidHotkey(cfg), "invalid hotkey reset");
                AssertEqual(new LocalConfig().hotkey, cfg.hotkey, "default restored");
            });

            Run("Providers.CreateHttpError gives a short message and a masked status detail", delegate
            {
                string key = "sk-secret-123";
                Providers.UpstreamException ex = Providers.CreateHttpError(
                    System.Net.HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"bad key " + key + "\"}}", key);
                AssertEqual("請求參數或音訊格式錯誤", ex.Message, "short message");
                AssertEqual("400\nbad key ***", ex.Detail, "detail is status + masked upstream message");

                ex = Providers.CreateHttpError((System.Net.HttpStatusCode)503, "", key);
                AssertEqual("上游服務錯誤 (503)", ex.Message, "server message");
                AssertEqual("503", ex.Detail, "empty body keeps status only");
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

            Run("CapsuleForm.TailOf never splits a surrogate pair", delegate
            {
                string text = "ab\U0001F600cd"; // a b [高代理 低代理] c d
                AssertEqual("cd", CapsuleForm.TailOf(text, 2), "plain tail");
                AssertEqual("cd", CapsuleForm.TailOf(text, 3), "starting on low surrogate skips the half emoji");
                AssertEqual("\U0001F600cd", CapsuleForm.TailOf(text, 4), "whole emoji kept");
                AssertEqual("", CapsuleForm.TailOf(text, 0), "zero length");
                AssertEqual(text, CapsuleForm.TailOf(text, text.Length), "whole text");
            });
            Run("CapsuleForm.FitTail keeps short text and shows the longest fitting tail after an ellipsis", delegate
            {
                using (Bitmap bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                using (Font font = new Font("Microsoft YaHei", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = CapsuleForm.CreatePreviewFormat())
                {
                    const float width = 200f;
                    AssertEqual("短句", CapsuleForm.FitTail(g, font, sf, "短句", width), "fits unchanged");

                    string longText = "今天下午三點開會，記得帶上週的報告還有那份預算表以及下個月的排程規劃";
                    string shown = CapsuleForm.FitTail(g, font, sf, longText, width);
                    Assert(shown.StartsWith("\u2026"), "starts with ellipsis");
                    string tail = shown.Substring(1);
                    Assert(tail.Length > 0 && longText.EndsWith(tail), "keeps the end of the text");
                    Assert(CapsuleForm.MeasureWidth(g, font, sf, shown) <= width, "fits the width");
                    string oneMore = "\u2026" + longText.Substring(longText.Length - tail.Length - 1);
                    Assert(CapsuleForm.MeasureWidth(g, font, sf, oneMore) > width, "is the longest tail that fits");
                }
            });
            Run("CapsuleForm.MeasureInk works with a substituted font instead of throwing", delegate
            {
                using (Font font = new Font("NoSuchFont-airasr", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    float top, bottom;
                    CapsuleForm.MeasureInk(font, "國", out top, out bottom);
                    Assert(bottom > top, "ink has height");
                    Assert(bottom - top < 20f, "ink height is within the em size range");
                }
            });
            Run("CapsuleRenderer.CreateFusedPath joins both capsules with tangent concave fillets", delegate
            {
                // 上方半寬 75、圓角 10；下方 0~180 半寬、頂邊 34、底邊 82、圓角 10；凹弧半徑 10
                const float cx = 200f, topHalf = 75f, botTop = 34f, botBottom = 82f, botHalf = 180f, r = 10f, fr = 10f;
                using (GraphicsPath p = CapsuleRenderer.CreateFusedPath(cx, 0f, topHalf, r, botTop, botBottom, botHalf, r, fr))
                {
                    RectangleF b = p.GetBounds();
                    Assert(Math.Abs(b.Left - (cx - botHalf)) < 0.01f && Math.Abs(b.Right - (cx + botHalf)) < 0.01f, "width spans the bottom capsule");
                    Assert(Math.Abs(b.Top) < 0.01f && Math.Abs(b.Bottom - botBottom) < 0.01f, "height spans top to bottom");
                    Assert(p.IsVisible(cx, 5f), "inside the top capsule");
                    Assert(p.IsVisible(cx, botBottom - 5f), "inside the bottom capsule");
                    Assert(!p.IsVisible(cx + topHalf + 2f, r + 2f), "outside the top capsule's straight side");
                    Assert(p.IsVisible(cx + topHalf + 0.5f, botTop - 0.5f), "corner between side and bottom edge is filled by the fillet");
                    Assert(!p.IsVisible(cx + topHalf + fr - 0.5f, botTop - fr + 0.5f), "fillet circle interior stays outside");
                    Assert(!p.IsVisible(cx - topHalf - fr + 0.5f, botTop - fr + 0.5f), "left fillet mirrors the right one");
                }
            });
            Run("CapsuleRenderer.Render keeps corners transparent and the body opaque", delegate
            {
                const int w = 120, h = 80;
                RoundRect body = new RoundRect(16f, 16f, 88f, 48f, 10f);
                using (GraphicsPath frame = CapsuleRenderer.CreatePath(body))
                using (GraphicsPath well = CapsuleRenderer.CreatePath(body.Inset(4f)))
                using (Bitmap bmp = CapsuleRenderer.Render(w, h, 1f, frame, well, body.Rect, Theme.Surface2))
                {
                    AssertEqual(0, (int)bmp.GetPixel(0, 0).A, "top-left corner is transparent");
                    AssertEqual(255, (int)bmp.GetPixel(60, 40).A, "center of the body is opaque");
                    Assert(bmp.GetPixel(60, h - 10).A > 0, "drop shadow falls below the body");
                }
            });
            Console.WriteLine(string.Format("Summary: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }
    }
}
