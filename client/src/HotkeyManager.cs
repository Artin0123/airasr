using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AirAsrClient
{
    public sealed class HotkeyManager : IDisposable
    {
        public const int WM_INPUT = 0x00FF;
        private const int RIDEV_INPUTSINK = 0x00000100;
        private const int RIM_TYPEKEYBOARD = 1;
        private const int RID_INPUT = 0x10000003;
        private const int RI_KEY_BREAK = 0x0001;
        private const int RI_KEY_E0 = 0x0002;
        private const long InjectedExtraInfo = 0x5A454E41L;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public int dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public int dwType;
            public int dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUT
        {
            public RAWINPUTHEADER header;
            public RAWKEYBOARD keyboard;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, int uiNumDevices, int cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetRawInputData(IntPtr hRawInput, int uiCommand, IntPtr pData, ref int pcbSize, int cbSizeHeader);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_NOREPEAT = 0x4000;
        private const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;
        private const int ProbeHotkeyId = 0x7FFF;

        // 分左右的修飾鍵名稱與 virtual-key；快捷鍵只接受這六個修飾鍵名稱，設定頁錄製也用它查詢實際狀態
        public static readonly Dictionary<string, int> ModifierVks = new Dictionary<string, int>
        {
            { "Left Ctrl", 0xA2 }, { "Right Ctrl", 0xA3 },
            { "Left Alt", 0xA4 }, { "Right Alt", 0xA5 },
            { "Left Shift", 0xA0 }, { "Right Shift", 0xA1 },
        };

        // 收不到放開的鍵（安全畫面）一定按下很久；只清按下超過這個時間的，避免事件排隊時誤刪剛按下的鍵
        private const int StaleAfterMs = 1000;

        private sealed class PressedKey
        {
            public int Vk;
            public int DownAt;
        }

        private readonly Dictionary<string, PressedKey> _pressedKeys = new Dictionary<string, PressedKey>(StringComparer.OrdinalIgnoreCase);
        private List<string> _targetCombo = new List<string>();

        // 查詢某個鍵現在是否真的按著、取得目前時間；測試時可替換
        internal Func<int, bool> IsKeyDown = delegate(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; };
        internal Func<int> Now = delegate { return Environment.TickCount; };

        // 錄製新快捷鍵時暫停觸發（仍持續記錄按鍵狀態）
        public bool Paused { get; set; }
        private bool _comboTriggered;
        // 單獨一個修飾鍵（如 Right Ctrl）改在放開時觸發，且按住期間沒按其他鍵，避免 Right Ctrl + C 誤觸
        private bool _soloArmed;

        public event Action OnHotkeyTriggered;
        public event Action OnEscapePressed;

        public HotkeyManager(IntPtr hwnd, string hotkeyText)
        {
            SetHotkey(hotkeyText);

            RAWINPUTDEVICE[] rid = new RAWINPUTDEVICE[1];
            rid[0].usUsagePage = 0x01; // Generic Desktop Controls
            rid[0].usUsage = 0x06;     // Keyboard
            rid[0].dwFlags = RIDEV_INPUTSINK;
            rid[0].hwndTarget = hwnd;

            RegisterRawInputDevices(rid, 1, Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        }

        public void SetHotkey(string hotkeyText)
        {
            _targetCombo = ParseHotkey(hotkeyText);
            _comboTriggered = false;
            _soloArmed = false;
        }

        public static List<string> ParseHotkey(string text)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            string[] parts = text.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.Length > 0 && !list.Contains(p))
                {
                    list.Add(p);
                }
            }
            return list;
        }

        // 向 Windows 試註冊再立刻取消，查詢此組合是否已被其他執行中的程式以 RegisterHotKey 註冊。
        // 只能查到當下開著、且用這個 API 註冊的程式；單獨修飾鍵無法查詢（API 需要一個非修飾鍵），一律回傳 false
        public static bool IsTakenByOtherApp(List<string> combo)
        {
            uint mods = MOD_NOREPEAT;
            Keys key = Keys.None;
            foreach (string name in combo)
            {
                string kind = ModifierKind(name);
                if (kind == "Ctrl") mods |= MOD_CONTROL;
                else if (kind == "Alt") mods |= MOD_ALT;
                else if (kind == "Shift") mods |= MOD_SHIFT;
                else if (!Enum.TryParse(name, out key)) return false;
            }
            if (key == Keys.None) return false;

            if (RegisterHotKey(IntPtr.Zero, ProbeHotkeyId, mods, (uint)key))
            {
                UnregisterHotKey(IntPtr.Zero, ProbeHotkeyId);
                return false;
            }
            return Marshal.GetLastWin32Error() == ERROR_HOTKEY_ALREADY_REGISTERED;
        }

        // 依 Microsoft 文件的寫法排列：修飾鍵在前，依 Ctrl、Alt、Shift，最後是一般鍵
        public static string FormatHotkey(IEnumerable<string> keys)
        {
            List<string> list = new List<string>(keys);
            string[] order = { "Win", "Ctrl", "Alt", "Shift" };
            list.Sort(delegate(string a, string b)
            {
                string ka = string.Equals(a, "Win", StringComparison.OrdinalIgnoreCase) ? "Win" : ModifierKind(a);
                string kb = string.Equals(b, "Win", StringComparison.OrdinalIgnoreCase) ? "Win" : ModifierKind(b);
                int ia = ka == null ? order.Length : Array.IndexOf(order, ka);
                int ib = kb == null ? order.Length : Array.IndexOf(order, kb);
                return ia.CompareTo(ib);
            });
            return string.Join(" + ", list.ToArray());
        }

        public static string NormalizeKeyName(int vKey, bool isE0)
        {
            switch (vKey)
            {
                case 0x11: // VK_CONTROL
                    return isE0 ? "Right Ctrl" : "Left Ctrl";
                case 0xA2:
                    return "Left Ctrl";
                case 0xA3:
                    return "Right Ctrl";
                case 0x10: // VK_SHIFT
                    return isE0 ? "Right Shift" : "Left Shift";
                case 0xA0:
                    return "Left Shift";
                case 0xA1:
                    return "Right Shift";
                case 0x12: // VK_MENU
                    return isE0 ? "Right Alt" : "Left Alt";
                case 0xA4:
                    return "Left Alt";
                case 0xA5:
                    return "Right Alt";
                case 0x1B:
                    return "Esc";
                case 0x5B:
                case 0x5C:
                    return "Win";
                default:
                    Keys k = (Keys)vKey;
                    return k.ToString();
            }
        }

        // 與常用快捷鍵衝突的組合（按鍵不會被攔下，前景程式也會收到）。來源：Wispr Flow 的 Windows 保留清單、
        // Microsoft 鍵盤設計指南（Ctrl+F4/F6、Alt+F4）、Windows 右鍵選單（Shift+F10）、
        // 本程式的貼上方式與純文字貼上（Ctrl+Shift+V）、瀏覽器切換分頁（Ctrl+1～9）
        private static readonly HashSet<string> ReservedCombos = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Ctrl+R", "Ctrl+A", "Ctrl+F", "Ctrl+G", "Ctrl+O",
            "Ctrl+S", "Ctrl+P", "Ctrl+N", "Ctrl+T", "Ctrl+W", "Ctrl+K", "Ctrl+B", "Ctrl+I", "Ctrl+U",
            "Ctrl+D0", "Ctrl+D1", "Ctrl+D2", "Ctrl+D3", "Ctrl+D4", "Ctrl+D5", "Ctrl+D6", "Ctrl+D7", "Ctrl+D8", "Ctrl+D9",
            "Ctrl+F4", "Ctrl+F5", "Ctrl+F6", "Ctrl+Shift+R", "Ctrl+Shift+T", "Ctrl+Shift+V",
            "Shift+F3", "Shift+F10", "Alt+F4",
        };

        // 回傳 Ctrl / Alt / Shift；不是那六個分左右的修飾鍵名稱時回傳 null
        private static string ModifierKind(string keyName)
        {
            if (!ModifierVks.ContainsKey(keyName)) return null;
            return keyName.Substring(keyName.IndexOf(' ') + 1);
        }

        private static bool IsFunctionKey(Keys k)
        {
            return k >= Keys.F1 && k <= Keys.F24;
        }

        // 規則依據：RegisterHotKey（修飾鍵 + 一個鍵、F12 保留、Win 保留給系統）、
        // Microsoft 鍵盤設計指南（建議組合、不用 Ctrl+Alt 與 Alt+字母）、Wispr Flow 的快捷鍵規則（最多 3 鍵、不可左右同鍵、保留清單）。
        // 可用時回傳 null，否則回傳原因
        public static string Validate(List<string> combo)
        {
            if (combo == null || combo.Count == 0) return "請按下快捷鍵";
            if (combo.Count > 3) return "最多 3 個鍵";

            List<string> mods = new List<string>();
            List<string> keys = new List<string>();
            foreach (string name in combo)
            {
                if (string.Equals(name, "Win", StringComparison.OrdinalIgnoreCase)) return "Win 鍵保留給 Windows";
                string kind = ModifierKind(name);
                if (kind == null)
                {
                    keys.Add(name);
                }
                else if (mods.Contains(kind))
                {
                    return "不能同時按左右兩個 " + kind;
                }
                else
                {
                    mods.Add(kind);
                }
            }

            if (keys.Count > 1) return "只能有一個非修飾鍵";
            if (keys.Count == 0)
            {
                return mods.Count == 1 && mods[0] == "Ctrl"
                    ? null
                    : "只按修飾鍵時只能用一個 Ctrl（Shift 會切換輸入法，Alt 會開啟選單）";
            }

            // 鍵名必須和實際按鍵產生的名稱一致，否則永遠觸發不了（例如手動改設定檔寫成 Ctrl 或 68）
            Keys k;
            if (!Enum.TryParse(keys[0], out k) || NormalizeKeyName((int)k, false) != keys[0]) return "不支援此按鍵";
            if (k == Keys.F12) return "F12 保留給偵錯器";

            // 按鍵不會被攔下、仍會送到前景程式，單獨一個鍵（含功能鍵）都會同時觸發該程式的功能
            if (mods.Count == 0) return "需要搭配 Ctrl、Alt 或 Shift";

            bool ctrl = mods.Contains("Ctrl");
            bool alt = mods.Contains("Alt");
            if (ctrl && alt) return "Ctrl + Alt 在部分語系等於 AltGr";

            bool letterOrDigit = (k >= Keys.A && k <= Keys.Z) || (k >= Keys.D0 && k <= Keys.D9);
            if (ctrl && !letterOrDigit && !IsFunctionKey(k)) return "Ctrl 只能搭配字母、數字或功能鍵";
            if (!ctrl && !IsFunctionKey(k)) return "Alt、Shift 只能搭配功能鍵";

            string normalized = (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (mods.Contains("Shift") ? "Shift+" : "") + k;
            if (ReservedCombos.Contains(normalized)) return "和常用快捷鍵衝突";
            return null;
        }

        public void ProcessRawInput(IntPtr lParam)
        {
            int dwSize = 0;
            GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref dwSize, Marshal.SizeOf(typeof(RAWINPUTHEADER)));
            if (dwSize <= 0) return;

            IntPtr buffer = Marshal.AllocHGlobal(dwSize);
            try
            {
                if (GetRawInputData(lParam, RID_INPUT, buffer, ref dwSize, Marshal.SizeOf(typeof(RAWINPUTHEADER))) != dwSize)
                {
                    return;
                }

                RAWINPUT raw = (RAWINPUT)Marshal.PtrToStructure(buffer, typeof(RAWINPUT));
                if (raw.header.dwType != RIM_TYPEKEYBOARD) return;
                if (raw.keyboard.ExtraInformation == (uint)InjectedExtraInfo) return;

                bool isBreak = (raw.keyboard.Flags & RI_KEY_BREAK) != 0;
                bool isE0 = (raw.keyboard.Flags & RI_KEY_E0) != 0;
                int vKey = raw.keyboard.VKey;
                if (vKey == 0xFF) return;

                // Distinguish Right Shift by MakeCode 0x36 when VKey is VK_SHIFT (0x10)
                if (vKey == 0x10 && raw.keyboard.MakeCode == 0x36)
                {
                    isE0 = true;
                }

                string keyName = NormalizeKeyName(vKey, isE0);
                int stateVk;
                HandleKey(keyName, ModifierVks.TryGetValue(keyName, out stateVk) ? stateVk : vKey, isBreak);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        // 按 Ctrl+Alt+Del、Win+L 等切到安全畫面時收不到放開，記錄會殘留已放開的鍵。
        // 每次按下時向 Windows 確認，移掉按下超過 StaleAfterMs 且其實沒按著的鍵。
        // 剛按下的鍵若也查不到（管理員視窗在前景等情況），代表查詢不可靠，這次不清
        private void PruneReleasedKeys(int justPressedVk)
        {
            if (_pressedKeys.Count <= 1 || !IsKeyDown(justPressedVk)) return;
            int now = Now();
            List<string> stale = new List<string>();
            foreach (KeyValuePair<string, PressedKey> kv in _pressedKeys)
            {
                PressedKey p = kv.Value;
                if (p.Vk != justPressedVk && now - p.DownAt > StaleAfterMs && !IsKeyDown(p.Vk)) stale.Add(kv.Key);
            }
            foreach (string name in stale) _pressedKeys.Remove(name);
        }

        // 處理一次按下或放開；從 ProcessRawInput 拆出以便單元測試
        internal void HandleKey(string keyName, int vk, bool isBreak)
        {
            bool soloModifier = _targetCombo.Count == 1 && ModifierKind(_targetCombo[0]) != null;

            if (isBreak)
            {
                _pressedKeys.Remove(keyName);
                if (Paused) _soloArmed = false;
                if (soloModifier && _soloArmed && string.Equals(keyName, _targetCombo[0], StringComparison.OrdinalIgnoreCase))
                {
                    _soloArmed = false;
                    Action soloHandler = OnHotkeyTriggered;
                    if (soloHandler != null) soloHandler();
                }
                if (_pressedKeys.Count == 0)
                {
                    _comboTriggered = false;
                }
                return;
            }

            if (_pressedKeys.ContainsKey(keyName)) return;
            PressedKey pressed = new PressedKey();
            pressed.Vk = vk;
            pressed.DownAt = Now();
            _pressedKeys[keyName] = pressed;
            PruneReleasedKeys(vk);

            if (Paused)
            {
                _soloArmed = false;
                return;
            }

            if (string.Equals(keyName, "Esc", StringComparison.OrdinalIgnoreCase))
            {
                _soloArmed = false;
                Action escHandler = OnEscapePressed;
                if (escHandler != null) escHandler();
                return;
            }

            if (soloModifier)
            {
                _soloArmed = _pressedKeys.Count == 1 &&
                             string.Equals(keyName, _targetCombo[0], StringComparison.OrdinalIgnoreCase);
                return;
            }

            if (!_comboTriggered && _targetCombo.Count > 0 && _pressedKeys.Count == _targetCombo.Count)
            {
                bool allMatch = true;
                for (int i = 0; i < _targetCombo.Count; i++)
                {
                    if (!_pressedKeys.ContainsKey(_targetCombo[i]))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    _comboTriggered = true;
                    Action handler = OnHotkeyTriggered;
                    if (handler != null) handler();
                }
            }
        }

        public void Dispose()
        {
            _pressedKeys.Clear();
        }
    }
}
