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

        private readonly HashSet<string> _pressedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<string> _targetCombo = new List<string>();
        private bool _comboTriggered;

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

        public static bool IsForbiddenKey(string keyName)
        {
            return string.Equals(keyName, "Esc", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(keyName, "Escape", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(keyName, "Win", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(keyName, "LWin", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(keyName, "RWin", StringComparison.OrdinalIgnoreCase);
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

                if (isBreak)
                {
                    _pressedKeys.Remove(keyName);
                    if (_pressedKeys.Count == 0)
                    {
                        _comboTriggered = false;
                    }
                    return;
                }

                bool newlyPressed = _pressedKeys.Add(keyName);
                if (!newlyPressed) return;

                if (string.Equals(keyName, "Esc", StringComparison.OrdinalIgnoreCase))
                {
                    Action escHandler = OnEscapePressed;
                    if (escHandler != null) escHandler();
                    return;
                }

                if (!_comboTriggered && _targetCombo.Count > 0 && _pressedKeys.Count == _targetCombo.Count)
                {
                    bool allMatch = true;
                    for (int i = 0; i < _targetCombo.Count; i++)
                    {
                        if (!_pressedKeys.Contains(_targetCombo[i]))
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
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void Dispose()
        {
            _pressedKeys.Clear();
        }
    }
}
