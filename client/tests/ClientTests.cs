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

            Run("Providers.DescribeCloudSources lists only fully configured sources", delegate
            {
                CloudSettings s = new CloudSettings();
                AssertEqual("尚未設定任何來源", Providers.DescribeCloudSources(s), "empty");

                s.sources.single.groq.endpoint = "https://g";
                s.sources.single.groq.key = "k";
                s.sources.single.groq.model = "m";
                s.sources.single.mistral.endpoint = "https://m";
                s.sources.single.mistral.key = "k";
                s.sources.single.mistral.model = "m";
                s.sources.single.google.endpoint = "https://x";
                s.sources.single.google.model = "m";
                AssertEqual("已設定 groq、mistral", Providers.DescribeCloudSources(s), "google without key is skipped");

                s.sources.realtime.google.endpoint = "wss://x";
                s.sources.realtime.google.key = "k";
                s.sources.realtime.google.model = "m";
                AssertEqual("已設定 groq、mistral、google 即時", Providers.DescribeCloudSources(s), "realtime ready");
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
                string raw = "{\"updatedAt\":123,\"sources\":{\"single\":{" +
                    "\"groq\":{\"endpoint\":\"e\",\"key\":\"k\",\"model\":\"m\",\"lang\":\"zh\"}," +
                    "\"google\":{\"endpoint\":\"e\",\"key\":\"k\",\"model\":\"m\",\"lang\":\"auto\",\"variant\":\"smart\"}}}}";
                CloudSettings s = json.Deserialize<CloudSettings>(raw);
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
                AssertEqual("轉寫失敗", ex.Error.Message, "short message");
                AssertEqual("轉寫失敗，詳情見紀錄", ex.Error.CapsuleText, "capsule points to the log");
                AssertEqual("400\nbad key ***", ex.Error.Detail, "detail is status + masked upstream message");
                Assert(!ex.Error.Retryable, "400 is not retryable");

                ex = Providers.CreateHttpError((System.Net.HttpStatusCode)503, "", key);
                AssertEqual("服務暫時異常，按快捷鍵重送，點此放棄", ex.Error.CapsuleText, "server message");
                AssertEqual("503", ex.Error.Detail, "empty body keeps status only");
                Assert(ex.Error.Retryable, "5xx is retryable");

                ex = Providers.CreateHttpError((System.Net.HttpStatusCode)429, "", key);
                Assert(ex.Error.Retryable, "429 is retryable");
                ex = Providers.CreateHttpError(System.Net.HttpStatusCode.Unauthorized, "", key);
                AssertEqual("金鑰無效或沒有權限", ex.Error.CapsuleText, "auth message has no hint");
                Assert(!ex.Error.Retryable, "401 is not retryable");
            });

            Run("Providers.CreateHttpError maps 403 to auth and 408 to a retryable timeout", delegate
            {
                Providers.UpstreamException ex = Providers.CreateHttpError(System.Net.HttpStatusCode.Forbidden, "", "k");
                AssertEqual("金鑰無效或沒有權限", ex.Error.Message, "403");
                Assert(!ex.Error.Retryable, "403 not retryable");
                ex = Providers.CreateHttpError(System.Net.HttpStatusCode.RequestTimeout, "", "k");
                AssertEqual("連線逾時", ex.Error.Message, "408");
                Assert(ex.Error.Retryable, "408 retryable");
                ex = Providers.CreateHttpError((System.Net.HttpStatusCode)422, "", "k");
                AssertEqual("轉寫失敗", ex.Error.Message, "other 4xx");
            });

            Run("Providers.ErrorFromException tells user cancel from timeout and keeps the inner cause", delegate
            {
                System.Threading.Tasks.TaskCanceledException tce = new System.Threading.Tasks.TaskCanceledException();
                AssertEqual("已取消傳送", Providers.ErrorFromException(tce, true, "k").Message, "Esc");
                DictError timeout = Providers.ErrorFromException(tce, false, "k");
                AssertEqual("連線逾時", timeout.Message, "HttpClient timeout");
                Assert(timeout.Retryable, "timeout retryable");

                Exception net = new System.Net.Http.HttpRequestException("傳送要求時發生錯誤",
                    new System.Net.WebException("無法解析遠端名稱 key=sk-1"));
                DictError netErr = Providers.ErrorFromException(net, false, "sk-1");
                AssertEqual("網路連線失敗", netErr.Message, "network");
                AssertEqual("傳送要求時發生錯誤\n無法解析遠端名稱 key=***", netErr.Detail, "inner cause kept and secret masked");

                AssertEqual("轉寫失敗", Providers.ErrorFromException(new InvalidOperationException("boom"), false, "k").Message, "other");
            });

            Run("Providers.TranscribeSingle returns Cancelled without a request when already cancelled", delegate
            {
                CloudSettings s = new CloudSettings();
                s.sources.single.groq.endpoint = "http://127.0.0.1:9/";
                s.sources.single.groq.key = "k";
                s.sources.single.groq.model = "m";
                System.Threading.CancellationTokenSource cts = new System.Threading.CancellationTokenSource();
                cts.Cancel();
                double elapsed;
                DictError err;
                Providers.TranscribeSingle(s, "groq", AudioCapture.WrapPcmAsWav(new byte[3200]), false, cts.Token, out elapsed, out err);
                Assert(err != null, "error returned");
                AssertEqual("已取消傳送", err.Message, "cancelled");
            });

            Run("Providers.IsRealtimeSourceReady requires endpoint, key and model", delegate
            {
                CloudSettings s = new CloudSettings();
                Assert(!Providers.IsRealtimeSourceReady(null), "null settings");
                Assert(!Providers.IsRealtimeSourceReady(s), "empty");
                s.sources.realtime.google.endpoint = "wss://x";
                s.sources.realtime.google.key = "k";
                Assert(!Providers.IsRealtimeSourceReady(s), "missing model");
                s.sources.realtime.google.model = "m";
                Assert(Providers.IsRealtimeSourceReady(s), "complete");
            });

            Run("PasteInjector.WaitUntil returns as soon as released and gives up after the timeout", delegate
            {
                int calls = 0;
                Assert(PasteInjector.WaitUntil(delegate { calls++; return calls >= 3; }, 1000, 1), "released on third check");
                AssertEqual(3, calls, "stops polling once released");
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                Assert(!PasteInjector.WaitUntil(delegate { return false; }, 50, 5), "never released");
                Assert(sw.ElapsedMilliseconds >= 50 && sw.ElapsedMilliseconds < 1000, "gave up near the timeout: " + sw.ElapsedMilliseconds);
            });

            Run("DictError capsule text always fits the fixed-width error capsule", delegate
            {
                using (Bitmap bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    // 用反射找出所有回傳 DictError 的公開工廠，新增種類不用手動登記
                    int checkedCount = 0;
                    foreach (System.Reflection.MethodInfo m in typeof(DictError).GetMethods(
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                    {
                        if (m.ReturnType != typeof(DictError)) continue;
                        object[] args = new object[m.GetParameters().Length];
                        for (int i = 0; i < args.Length; i++) args[i] = "x";
                        DictError err = (DictError)m.Invoke(null, args);
                        Assert(CapsuleForm.ErrorTextFits(g, err.CapsuleText), "too wide: " + err.CapsuleText);
                        checkedCount++;
                    }
                    Assert(checkedCount >= 14, "found all factories: " + checkedCount);
                    Assert(CapsuleForm.ErrorTextFits(g, DictError.KeptCapsuleText), "too wide: " + DictError.KeptCapsuleText);
                }
                AssertEqual("", DictError.NoSource().Detail, "no placeholder detail");
                AssertEqual("", DictError.Transcribe("轉寫失敗").Detail, "detail equal to message is dropped");
            });

            Run("DictError.FromPaste explains the failure and tells whether the text is on the clipboard", delegate
            {
                PasteStatus[] failures = { PasteStatus.ClipboardFailed, PasteStatus.ElevatedFallback, PasteStatus.ModifiersHeld, PasteStatus.SendFailed };
                foreach (PasteStatus s in failures)
                {
                    DictError err = DictError.FromPaste(s);
                    Assert(!err.Retryable, "not kept for re-paste: " + s);
                    AssertEqual(err.Message, err.CapsuleText, "capsule shows the message: " + s);
                    Assert(err.Detail.Length > 0, "detail explains why: " + s);
                }
                AssertEqual("貼上失敗，剪貼簿無法使用", DictError.FromPaste(PasteStatus.ClipboardFailed).Message, "not on clipboard");
                AssertEqual("貼上失敗，文字已留在剪貼簿", DictError.FromPaste(PasteStatus.SendFailed).Message, "on clipboard");
                Assert(DictError.FromPaste(PasteStatus.ModifiersHeld).Detail.Contains("2 秒"), "modifier wait in seconds");
            });

            Run("DictError factories keep the capsule kinds apart", delegate
            {
                AssertEqual("尚未設定轉寫來源", DictError.NoSource().CapsuleText, "plain");
                Assert(!DictError.NoSource().Retryable, "plain is not retryable");
                AssertEqual("轉寫失敗，詳情見紀錄", DictError.Transcribe("x").CapsuleText, "see log");
                AssertEqual("連線逾時，按快捷鍵重送，點此放棄", DictError.Timeout("x").CapsuleText, "resend");
                Assert(DictError.Timeout("x").Retryable, "resend is retryable");
                AssertEqual("", DictError.PasteFailed("貼上失敗，文字已留在剪貼簿").Detail, "detail equal to message is dropped");
            });


            Run("CapsuleForm relative position keeps edges and center across screens and scales", delegate
            {
                Rectangle a = new Rectangle(0, 0, 1920, 1040);          // 100%
                Rectangle b = new Rectangle(1920, -200, 2560, 1400);    // 150%，在右邊、位置偏上
                double rx, ry;

                // 預設位置在任何螢幕都在工作區內
                Point d = CapsuleForm.DefaultAnchor(b, 1.5f);
                Assert(b.Contains(d), "default inside: " + d);

                // 同一個螢幕來回換算不變
                Point p = new Point(700, 300);
                CapsuleForm.ToRelative(p, a, 1f, out rx, out ry);
                AssertEqual(p, CapsuleForm.FromRelative(rx, ry, a, 1f), "round trip");

                // 貼右下角的，換到別的螢幕還是貼右下角，而且整個即時版型都在工作區內
                Rectangle ra = CapsuleForm.AnchorRange(a, 1f);
                CapsuleForm.ToRelative(new Point(ra.Right, ra.Bottom), a, 1f, out rx, out ry);
                AssertEqual(1.0, rx, "right edge");
                AssertEqual(1.0, ry, "bottom edge");
                Point q = CapsuleForm.FromRelative(rx, ry, b, 1.5f);
                int side = (int)Math.Round((360 - 150) / 2f * 1.5f);
                AssertEqual(b.Right, q.X + (int)Math.Round(150 * 1.5f) + side, "realtime layout touches right edge");
                AssertEqual(b.Bottom, q.Y + (int)Math.Round((2 * 48 - 14) * 1.5f), "realtime layout touches bottom");

                // 置中的換螢幕還是置中
                Point c = new Point(ra.Left + ra.Width / 2, ra.Top + ra.Height / 2);
                CapsuleForm.ToRelative(c, a, 1f, out rx, out ry);
                Rectangle rb = CapsuleForm.AnchorRange(b, 1.5f);
                Point cb = CapsuleForm.FromRelative(rx, ry, b, 1.5f);
                Assert(Math.Abs(cb.X - (rb.Left + rb.Width / 2)) <= 1 && Math.Abs(cb.Y - (rb.Top + rb.Height / 2)) <= 1, "center stays center: " + cb);

                // 拖出螢幕外放開：收回範圍內
                CapsuleForm.ToRelative(new Point(-500, 5000), a, 1f, out rx, out ry);
                AssertEqual(0.0, rx, "clamped left");
                AssertEqual(1.0, ry, "clamped bottom");
            });


            Run("SoundCue sweep has the right length, peak, and silent edges", delegate
            {
                byte[] wav = SoundCue.BuildSweepWav(SoundCue.SweepLowHz, SoundCue.SweepHighHz, SoundCue.SweepMs);
                int samples = (wav.Length - 44) / 2;
                AssertEqual(AudioCapture.SampleRate * SoundCue.SweepMs / 1000, samples, "length");
                int peak = 0;
                for (int i = 0; i < samples; i++) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(wav, 44 + 2 * i)));
                AssertEqual((int)Math.Round(SoundCue.Peak * 32767), peak, "peak volume");
                AssertEqual(0, (int)BitConverter.ToInt16(wav, 44), "starts silent");
                Assert(Math.Abs((int)BitConverter.ToInt16(wav, wav.Length - 2)) < 200, "fades out at the end");
            });

            Run("PasteInjector reads the clipboard history switch as a DWORD 1 only", delegate
            {
                Assert(PasteInjector.IsHistoryValueOn(1), "1 is on");
                Assert(!PasteInjector.IsHistoryValueOn(0), "0 is off");
                Assert(!PasteInjector.IsHistoryValueOn(null), "missing is off");
                Assert(!PasteInjector.IsHistoryValueOn("1"), "string is off");
                Assert(!PasteInjector.IsHistoryValueOn(1L), "qword is off");
            });

            Run("PasteInjector.ShouldRestore keeps the transcript only when Win+V has the original", delegate
            {
                Assert(PasteInjector.ShouldRestore(false, false, false), "history off: restore");
                Assert(!PasteInjector.ShouldRestore(true, false, false), "history on: keep the transcript");
                Assert(PasteInjector.ShouldRestore(true, true, false), "history on but original excluded (password): restore");
                Assert(!PasteInjector.ShouldRestore(false, false, true), "user copied meanwhile: never overwrite");
                Assert(!PasteInjector.ShouldRestore(true, true, true), "user copied meanwhile, excluded original: never overwrite");
            });

            Run("CapsuleForm realtime top capsule looks the same as the single capsule", delegate
            {
                // 有沒有預覽文字會在這兩種版型間切換，上方計時膠囊的受光必須一樣。
                // 比較下方文字膠囊頂邊以上、離左右圓頭 radius 以內的部分（兩邊形狀完全相同；圓頭邊緣因 1/4 像素對齊差異只比較形狀不比較抗鋸齒）
                const float s = 1.25f;
                int pad = (int)Math.Round(CapsuleRenderer.ShadowPad * s);
                int sw = (int)Math.Round(150 * s), sh = (int)Math.Round(48 * s);
                int rw = (int)Math.Round(360 * s), rh = (int)Math.Round((2 * 48 - 14) * s);
                int offX = (int)Math.Round((rw - sw) / 2f);
                int edge = (int)Math.Ceiling(CapsuleRenderer.Radius * s);
                // 再往下是單獨膠囊底邊的內陰影，融合外形在那裡接到下方文字膠囊，形狀本來就不同
                int rows = pad + (int)Math.Floor((48 - 14 - 4) * s);
                int worst = 0;
                using (Bitmap single = CapsuleForm.BuildBackground(false, sw, sh, pad, s))
                using (Bitmap fused = CapsuleForm.BuildBackground(true, rw, rh, pad, s))
                {
                    // 第一列是頂邊的抗鋸齒，兩邊差 1/4 像素對齊，不比
                    for (int y = pad + 1; y < rows; y++)
                    {
                        for (int x = pad + edge; x < pad + sw - edge; x++)
                        {
                            Color a = single.GetPixel(x, y), b = fused.GetPixel(x + offX, y);
                            worst = Math.Max(worst, Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Max(Math.Abs(a.B - b.B), Math.Abs(a.A - b.A)))));
                        }
                    }
                }
                Assert(worst <= 3, "largest channel difference in the top capsule: " + worst);
            });
            Run("GoogleLiveClient finish rules: only generationComplete after the end counts, pre-end candidate until new speech", delegate
            {
                System.Web.Script.Serialization.JavaScriptSerializer js = Net.CreateSerializer();
                const string final = "{\"serverContent\":{\"inputTranscription\":{\"text\":\"第一句\"}}}";
                const string complete = "{\"serverContent\":{\"generationComplete\":true}}";
                byte[] voiced = new byte[3200];
                voiced[100] = 0x00; voiced[101] = 0x10; // 4096，遠高於 -60 dBFS
                byte[] silent = new byte[3200];

                using (GoogleLiveClient c = new GoogleLiveClient(new CloudSettings(), false))
                {
                    // 錄音中途完成的語音回合：不算完成，但同一回合有定稿就是候選完成
                    c.HandleServerMessage(js, final);
                    c.HandleServerMessage(js, complete);
                    Assert(!c.CompleteAfterEnd, "pre-end completion is not the end");
                    Assert(c.CandidateComplete, "final + completion before the end is a candidate");
                    c.SendAudioChunk(silent, AudioCapture.IsVoiced(silent));
                    Assert(c.CandidateComplete, "silence keeps the candidate");
                    c.SendAudioChunk(voiced, AudioCapture.IsVoiced(voiced));
                    Assert(!c.CandidateComplete, "new speech cancels the candidate");

                    // 沒有定稿的回合（純靜音）不算候選
                    c.HandleServerMessage(js, complete);
                    Assert(!c.CandidateComplete, "completion without a final is not a candidate");

                    // 結束訊號之後的 generationComplete 才是完成
                    c.MarkEndSent();
                    c.HandleServerMessage(js, complete);
                    Assert(c.CompleteAfterEnd, "completion after the end");
                }
            });

            Run("AudioCapture.IsVoiced uses the peak against -60 dBFS", delegate
            {
                byte[] pcm = new byte[320];
                Assert(!AudioCapture.IsVoiced(pcm), "all zero");
                pcm[10] = 32; pcm[11] = 0;                  // 32 / 32768 ≈ -60.2 dBFS
                Assert(!AudioCapture.IsVoiced(pcm), "just below");
                pcm[10] = 33;                               // ≈ -59.9 dBFS
                Assert(AudioCapture.IsVoiced(pcm), "just above");
                pcm[10] = unchecked((byte)-33); pcm[11] = 0xFF; // -33
                Assert(AudioCapture.IsVoiced(pcm), "negative sample");
            });

            Run("LocalStore.InstanceMutexName is one lock per folder", delegate
            {
                string a = LocalStore.InstanceMutexName(@"C:\Tools\airasr\");
                AssertEqual(a, LocalStore.InstanceMutexName(@"c:\tools\AIRASR"), "same folder, any case or trailing slash");
                Assert(a != LocalStore.InstanceMutexName(@"C:\dev\airasr\client\dist"), "other folder gets another lock");
                Assert(a.StartsWith("Local\\") && a.IndexOf('\\', 6) < 0, "no backslash after the namespace: " + a);
            });

            Run("Providers.NormalizeSingleSource falls back to the first source", delegate
            {
                AssertEqual("mistral", Providers.NormalizeSingleSource(" Mistral "), "case and spaces");
                AssertEqual("groq", Providers.NormalizeSingleSource("whisper"), "unknown");
                AssertEqual("groq", Providers.NormalizeSingleSource(null), "null");
            });

            Run("AudioCapture.RmsToMeterLevel matches the web rmsToMeterPercent", delegate
            {
                AssertEqual(0.0, AudioCapture.RmsToMeterLevel(0), "silence");
                AssertEqual(0.0, AudioCapture.RmsToMeterLevel(0.001), "-60 dB threshold");
                AssertEqual(0.0, AudioCapture.RmsToMeterLevel(Math.Pow(10, -52 / 20.0)), "-52 dB is empty");
                AssertEqual(1.0, AudioCapture.RmsToMeterLevel(Math.Pow(10, -10 / 20.0)), "-10 dB is full");
                AssertEqual(1.0, AudioCapture.RmsToMeterLevel(1.0), "clipped above -10 dB");
                double speech = AudioCapture.RmsToMeterLevel(Math.Pow(10, -30 / 20.0));
                Assert(Math.Abs(speech - 22.0 / 42.0) < 1e-9, "-30 dB speech is about half: " + speech);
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
                t1.session = 1;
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
                t2.session = 2;
                t2.chars = 8;
                t2.duration = 1.5;
                entries.Add(t2);

                LogStats stats = LogStore.ComputeStats(entries);
                AssertEqual(2, stats.count, "count");
                AssertEqual(20, stats.chars, "chars");
                AssertEqual(4.0, stats.duration, "duration");
            });

            Run("LogStore.ComputeStats counts a realtime session once", delegate
            {
                List<LogEntry> entries = new List<LogEntry>();
                for (int i = 0; i < 3; i++)
                {
                    LogEntry rt = new LogEntry();
                    rt.type = "transcript";
                    rt.mode = "realtime";
                    rt.session = 1000;
                    rt.chars = 5;
                    rt.duration = 2.0;
                    entries.Add(rt);
                }
                LogEntry single = new LogEntry();
                single.type = "transcript";
                single.mode = "single";
                single.session = 2000;
                single.chars = 4;
                single.duration = 3.0;
                entries.Add(single);

                LogStats stats = LogStore.ComputeStats(entries);
                AssertEqual(2, stats.count, "3 sentences of one session + 1 single = 2");
                AssertEqual(19, stats.chars, "chars");
                AssertEqual(9.0, stats.duration, "durations are per-sentence increments");
            });

            Run("LogStore formats durations and stats in Chinese", delegate
            {
                AssertEqual("0 秒", LogStore.FormatDuration(0), "zero");
                AssertEqual("3.2 秒", LogStore.FormatDuration(3.24), "one decimal under a minute");
                AssertEqual("45 秒", LogStore.FormatDuration(45), "whole seconds");
                AssertEqual("1 分", LogStore.FormatDuration(59.97), "rounds up to a minute");
                AssertEqual("3 分 12 秒", LogStore.FormatDuration(192.4), "minutes and seconds");
                AssertEqual("3 分 5 秒", LogStore.FormatDuration(185), "minutes and seconds");
                AssertEqual("59 分 59 秒", LogStore.FormatDuration(3599), "just under an hour");
                AssertEqual("1 小時 2 分", LogStore.FormatDuration(3725), "hours drop seconds");
                AssertEqual("1 小時", LogStore.FormatDuration(3605), "zero minutes omitted");
                AssertEqual("2 小時", LogStore.FormatDuration(7170), "59.5 minutes rounds up to the next hour");
                AssertEqual("30 小時 5 分", LogStore.FormatDuration(108300), "hours never roll over into days");

                LogStats s = new LogStats();
                AssertEqual("還沒有聽寫紀錄（最近 7 天）", LogStore.FormatStats(s), "empty");
                s.count = 12;
                s.duration = 192;
                s.chars = 1234;
                AssertEqual("聽寫 12 次，共 3 分 12 秒、1,234 字（最近 7 天）", LogStore.FormatStats(s), "sentence");
            });

            Run("LogStore.FormatEntries formats single, realtime and error entries", delegate
            {
                List<LogEntry> entries = new List<LogEntry>();

                LogEntry err = new LogEntry();
                err.type = "error";
                err.summary = "尚未設定轉寫來源";
                err.timestamp = 1;
                entries.Add(err);

                string[] sentences = { "第一句", "第二句" };
                for (int i = 0; i < sentences.Length; i++)
                {
                    LogEntry rt = new LogEntry();
                    rt.type = "transcript";
                    rt.mode = "realtime";
                    rt.source = "google";
                    rt.app = "notepad.exe";
                    rt.session = 500;
                    rt.duration = 2.5;
                    rt.detail = sentences[i];
                    rt.timestamp = 2 + i;
                    entries.Add(rt);
                }

                LogEntry single = new LogEntry();
                single.type = "transcript";
                single.mode = "single";
                single.source = "groq";
                single.duration = 3.2;
                single.elapsed = 1.1;
                single.resent = true;
                single.detail = "你好";
                single.timestamp = 10;
                entries.Add(single);

                string text = LogStore.FormatEntries(entries);
                string[] lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
                AssertEqual(6, lines.Length, "line count: " + text);
                Assert(lines[0].EndsWith("] 尚未設定轉寫來源"), "oldest error on top: " + lines[0]);
                Assert(lines[1].EndsWith("] Google 即時 5 秒，貼到 notepad.exe"), "realtime header: " + lines[1]);
                AssertEqual("  第一句", lines[2], "first sentence in order");
                AssertEqual("  第二句", lines[3], "second sentence in order");
                Assert(lines[4].EndsWith("] 重送 Groq 3.2 秒，處理 1.1 秒"), "newest single at the bottom: " + lines[4]);
                AssertEqual("  你好", lines[5], "single text");
                Assert(!text.Contains("[]"), "no empty app brackets");
            });

            Run("DictationController.IsStalePress drops presses made before the screen changed", delegate
            {
                Assert(DictationController.IsStalePress(1000, 1001), "pressed 1 ms before the change");
                Assert(!DictationController.IsStalePress(1001, 1001), "same tick counts");
                Assert(!DictationController.IsStalePress(1500, 1001), "pressed after the change");
                Assert(DictationController.IsStalePress(int.MaxValue - 5, int.MinValue + 5), "before, across tick wraparound");
                Assert(!DictationController.IsStalePress(int.MinValue + 5, int.MaxValue - 5), "after, across tick wraparound");
            });

            Run("CapsuleForm.PushLevelFromCenter spreads new levels outward symmetrically", delegate
            {
                float[] bars = new float[6];
                CapsuleForm.PushLevelFromCenter(bars, 0.3f);
                CapsuleForm.PushLevelFromCenter(bars, 0.6f);
                CapsuleForm.PushLevelFromCenter(bars, 0.9f);
                AssertEqual("0.3,0.6,0.9,0.9,0.6,0.3", string.Join(",", Array.ConvertAll(bars, b => b.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))), "newest in the middle, oldest at the edges");
                CapsuleForm.PushLevelFromCenter(bars, 0.1f);
                AssertEqual("0.6,0.9,0.1,0.1,0.9,0.6", string.Join(",", Array.ConvertAll(bars, b => b.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))), "oldest drops off both edges");
            });

            Run("CapsuleForm.IsShellWindow ignores taskbars, desktop and switchers but not apps", delegate
            {
                Assert(CapsuleForm.IsShellWindow("Shell_TrayWnd"), "primary taskbar");
                Assert(CapsuleForm.IsShellWindow("Shell_SecondaryTrayWnd"), "secondary taskbar");
                Assert(CapsuleForm.IsShellWindow("XamlExplorerHostIslandWindow"), "Win11 Alt+Tab");
                Assert(CapsuleForm.IsShellWindow("MultitaskingViewFrame"), "Win10 Alt+Tab");
                Assert(CapsuleForm.IsShellWindow("WorkerW"), "desktop");
                Assert(!CapsuleForm.IsShellWindow("Chrome_WidgetWin_1"), "browser / Electron app");
                Assert(!CapsuleForm.IsShellWindow("Notepad"), "notepad");
                Assert(!CapsuleForm.IsShellWindow(""), "unknown class");
            });

            Run("CapsuleForm.ExceedsDragThreshold treats small jitter as a click", delegate
            {
                Size drag = new Size(4, 4);
                Assert(!CapsuleForm.ExceedsDragThreshold(0, 0, drag), "no movement");
                Assert(!CapsuleForm.ExceedsDragThreshold(4, -4, drag), "within threshold on both axes");
                Assert(CapsuleForm.ExceedsDragThreshold(5, 0, drag), "beyond horizontally");
                Assert(CapsuleForm.ExceedsDragThreshold(0, -5, drag), "beyond vertically");
            });

            Run("LogStore.FormatEntries keeps one realtime session together around an error", delegate
            {
                List<LogEntry> entries = new List<LogEntry>();
                Func<string, long, long, LogEntry> rt = delegate(string text, long session, long ts)
                {
                    LogEntry e = new LogEntry();
                    e.type = "transcript";
                    e.mode = "realtime";
                    e.source = "google";
                    e.session = session;
                    e.duration = 1;
                    e.detail = text;
                    e.timestamp = ts;
                    return e;
                };
                entries.Add(rt("新一", 700, 3));
                LogEntry err = new LogEntry();
                err.type = "error";
                err.summary = "貼上失敗，文字已留在剪貼簿";
                err.timestamp = 4;
                entries.Add(err);
                entries.Add(rt("新二", 700, 5));

                string[] lines = LogStore.FormatEntries(entries).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
                AssertEqual(4, lines.Length, "line count: " + string.Join(" | ", lines));
                Assert(lines[0].EndsWith("] 貼上失敗，文字已留在剪貼簿"), "error before the block: " + lines[0]);
                Assert(lines[1].EndsWith("] Google 即時 2 秒"), "session block at its newest entry: " + lines[1]);
                AssertEqual("  新一", lines[2], "first sentence");
                AssertEqual("  新二", lines[3], "second sentence stays in the same block");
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
