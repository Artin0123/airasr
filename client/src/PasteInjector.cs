using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace AirAsrClient
{
    // 只有明確知道沒貼上的情況才算失敗；按鍵送出後目標程式有沒有收下，系統不會告訴我們，一律當成功
    public enum PasteStatus
    {
        Success,
        ElevatedFallback,   // 前景是系統管理員權限的視窗，模擬按鍵會被擋：文字留在剪貼簿
        ClipboardFailed,    // 剪貼簿被占用或寫不進去：文字不在剪貼簿，原本的內容不動
        ModifiersHeld,      // 修飾鍵一直沒放開：文字留在剪貼簿
        SendFailed,         // 系統拒絕模擬按鍵（例如鎖定畫面、UAC 視窗在前景）：文字留在剪貼簿
        RestoreFailed       // 要還原時：已貼上，但剪貼簿一直被占用，原本的內容沒放回去，剪貼簿現在是轉寫文字
    }

    public static class PasteInjector
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int ERROR_ACCESS_DENIED = 5;
        private const uint CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;
        private const int INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private static readonly IntPtr InjectedTag = new IntPtr(0x5A454E41);

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public int type;
            public INPUTUNION u;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll")]
        private static extern uint EnumClipboardFormats(uint format);

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll")]
        private static extern UIntPtr GlobalSize(IntPtr hMem);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterClipboardFormat(string lpszFormat);

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        internal static int GetInputStructSize()
        {
            return Marshal.SizeOf(typeof(INPUT));
        }

        public static string GetForegroundAppName()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return "";
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return "";
                Process p = Process.GetProcessById((int)pid);
                return p.ProcessName + ".exe";
            }
            catch
            {
                return "";
            }
        }

        private static bool IsForegroundElevated()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;

            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return false;

            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return err == ERROR_ACCESS_DENIED;
            }
            CloseHandle(hProc);
            return false;
        }

        private static bool ShouldSkipFormat(uint fmt)
        {
            // 略過 GDI handle 格式 (2, 3, 9, 14) 與私有/保留區間 (0x0080-0x00BF, 0x0300-0x03FF)
            if (fmt == 2 || fmt == 3 || fmt == 9 || fmt == 14) return true;
            if (fmt >= 0x0080 && fmt <= 0x00BF) return true;
            if (fmt >= 0x0300 && fmt <= 0x03FF) return true;
            return false;
        }

        private sealed class ClipboardFormatData
        {
            public uint Format;
            public byte[] Bytes;
        }

        private static List<ClipboardFormatData> BackupClipboard()
        {
            List<ClipboardFormatData> backup = new List<ClipboardFormatData>();
            uint fmt = 0;
            while ((fmt = EnumClipboardFormats(fmt)) != 0)
            {
                if (ShouldSkipFormat(fmt)) continue;
                IntPtr handle = GetClipboardData(fmt);
                if (handle == IntPtr.Zero) continue;

                ulong size = (ulong)GlobalSize(handle);
                if (size == 0 || size > 32 * 1024 * 1024) continue;

                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) continue;
                try
                {
                    byte[] data = new byte[(int)size];
                    Marshal.Copy(ptr, data, 0, data.Length);
                    ClipboardFormatData item = new ClipboardFormatData();
                    item.Format = fmt;
                    item.Bytes = data;
                    backup.Add(item);
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            return backup;
        }

        private static bool SetClipboardBytes(uint format, byte[] bytes)
        {
            IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, new UIntPtr((uint)bytes.Length));
            if (hMem == IntPtr.Zero) return false;
            IntPtr ptr = GlobalLock(hMem);
            if (ptr == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return false;
            }
            try
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
            }
            finally
            {
                GlobalUnlock(hMem);
            }
            if (SetClipboardData(format, hMem) == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return false;
            }
            return true;
        }

        // 剪貼簿同一時間只能被一個程式打開，別的程式（剪貼簿工具、遠端桌面的 rdpclip、Office）正在讀寫時會打不開。
        // 實測本機剛改完剪貼簿後連續打開 30 輪都沒被占過，所以重試只是保險：
        // 貼上前最多等 OpenRetryMs（等越久貼得越慢）；還原在背景，最多等 RestoreRetryMs
        private const int OpenRetryMs = 100;
        private const int RestoreRetryMs = 1000;
        private const int OpenRetryStepMs = 20;

        private static bool TryOpenClipboardWithRetry()
        {
            return TryOpenClipboardWithRetry(OpenRetryMs);
        }

        private static bool TryOpenClipboardWithRetry(int maxWaitMs)
        {
            for (int waited = 0; ; waited += OpenRetryStepMs)
            {
                if (OpenClipboard(IntPtr.Zero)) return true;
                if (waited >= maxWaitMs) return false;
                Thread.Sleep(OpenRetryStepMs);
            }
        }

        // 加上這個格式（內容不拘）的剪貼簿不會被剪貼簿歷程記錄與雲端剪貼簿收進去
        private static readonly uint ExcludeFromHistoryFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");

        // 呼叫前剪貼簿必須已經開啟。放回的是使用者原本的內容，歷程記錄裡本來就有，
        // 不排除的話會被再記一次（實測：轉寫文字停 1 秒再還原，原本的內容就多一筆重複）
        private static void WriteBackup(List<ClipboardFormatData> backup)
        {
            EmptyClipboard();
            for (int i = 0; i < backup.Count; i++)
            {
                SetClipboardBytes(backup[i].Format, backup[i].Bytes);
            }
            if (ExcludeFromHistoryFormat != 0) SetClipboardBytes(ExcludeFromHistoryFormat, new byte[4]);
        }

        // 回傳是否放回去了
        private static bool RestoreClipboard(List<ClipboardFormatData> backup)
        {
            if (!TryOpenClipboardWithRetry(RestoreRetryMs)) return false;
            try
            {
                WriteBackup(backup);
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        private static INPUT KeyEvent(ushort vk, bool keyUp)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u.ki.wVk = vk;
            input.u.ki.dwFlags = keyUp ? KEYEVENTF_KEYUP : 0;
            input.u.ki.dwExtraInfo = InjectedTag;
            return input;
        }

        // 回傳系統是否收下全部按鍵
        private static bool SendPasteKeys(string writeMethod)
        {
            const ushort VK_SHIFT = 0x10;
            const ushort VK_CONTROL = 0x11;
            const ushort VK_INSERT = 0x2D;
            const ushort VK_V = 0x56;

            INPUT[] inputs;
            if (string.Equals(writeMethod, "ctrlshiftv", StringComparison.OrdinalIgnoreCase))
            {
                inputs = new INPUT[]
                {
                    KeyEvent(VK_CONTROL, false),
                    KeyEvent(VK_SHIFT, false),
                    KeyEvent(VK_V, false),
                    KeyEvent(VK_V, true),
                    KeyEvent(VK_SHIFT, true),
                    KeyEvent(VK_CONTROL, true)
                };
            }
            else if (string.Equals(writeMethod, "shiftinsert", StringComparison.OrdinalIgnoreCase))
            {
                inputs = new INPUT[]
                {
                    KeyEvent(VK_SHIFT, false),
                    KeyEvent(VK_INSERT, false),
                    KeyEvent(VK_INSERT, true),
                    KeyEvent(VK_SHIFT, true)
                };
            }
            else
            {
                inputs = new INPUT[]
                {
                    KeyEvent(VK_CONTROL, false),
                    KeyEvent(VK_V, false),
                    KeyEvent(VK_V, true),
                    KeyEvent(VK_CONTROL, true)
                };
            }

            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT))) == (uint)inputs.Length;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        // 等修飾鍵放開的上限。正常按完組合鍵不到 1 秒就會放開；超過這個時間多半是使用者正按著鍵在做別的事，
        // 或放開的訊號被其他程式吃掉（鍵卡住）。逾時不貼上，文字留在剪貼簿，不會遺失，也不會卡住後面的貼上
        internal const int ModifierWaitMs = 2000;

        private static readonly int[] ModifierVks = { 0x10, 0x11, 0x12, 0x5B, 0x5C }; // Shift、Ctrl、Alt、左右 Win

        private static bool AnyModifierHeld()
        {
            for (int i = 0; i < ModifierVks.Length; i++)
            {
                if ((GetAsyncKeyState(ModifierVks[i]) & 0x8000) != 0) return true;
            }
            return false;
        }

        // 每隔一段時間檢查一次 released，放開就回傳 true；超過 timeoutMs 回傳 false。拆出來以便單元測試
        internal static bool WaitUntil(Func<bool> released, int timeoutMs, int pollMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!released())
            {
                if (sw.ElapsedMilliseconds >= timeoutMs) return false;
                Thread.Sleep(pollMs);
            }
            return true;
        }

        // 貼上後等目標程式讀走剪貼簿的時間：之後才能還原，或讓下一段（即時模式的下一句）換上剪貼簿
        private const int PasteSettleMs = 120;

        // Windows「設定 > 系統 > 剪貼簿 > 剪貼簿歷程記錄」的開關（按 Win+V 跳出的「開啟」也寫這裡），1 是開；
        // 從沒切換過時沒有這個值，與 Windows 預設相同當成關閉
        public static bool IsHistoryEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Clipboard"))
                {
                    return IsHistoryValueOn(key != null ? key.GetValue("EnableClipboardHistory") : null);
                }
            }
            catch
            {
                return false;
            }
        }

        // 只有 DWORD 1 算開；沒有這個值、其他型別都當成關閉（關閉時會還原，是不影響使用者的那一邊）
        internal static bool IsHistoryValueOn(object value)
        {
            return value is int && (int)value == 1;
        }

        // 貼完要不要把原本的剪貼簿放回去：
        // - 等待中使用者複製了新東西（剪貼簿序號變了）：不還原，以免蓋掉
        // - 沒開歷程記錄：還原，不影響使用者
        // - 開了歷程記錄：不還原，Win+V 第二筆就是原本的內容；但原本的內容本來就不進 Win+V（密碼管理器等複製時加了排除標記）時，
        //   換掉就找不回來，所以照樣還原
        internal static bool ShouldRestore(bool historyOn, bool originalExcluded, bool clipboardChanged)
        {
            if (clipboardChanged) return false;
            return !historyOn || originalExcluded;
        }

        // 程式要求剪貼簿不進歷程記錄的兩種標記：ExcludeClipboardContentFromMonitorProcessing（有就算），
        // CanIncludeInClipboardHistory（DWORD 0）
        private static readonly uint CanIncludeInHistoryFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");

        private static bool IsExcludedFromHistory(List<ClipboardFormatData> backup)
        {
            for (int i = 0; i < backup.Count; i++)
            {
                ClipboardFormatData d = backup[i];
                if (ExcludeFromHistoryFormat != 0 && d.Format == ExcludeFromHistoryFormat) return true;
                if (CanIncludeInHistoryFormat != 0 && d.Format == CanIncludeInHistoryFormat && d.Bytes.Length >= 4 && BitConverter.ToInt32(d.Bytes, 0) == 0) return true;
            }
            return false;
        }

        // 最近一次自己寫入剪貼簿後的序號：即時模式結束時用來判斷使用者在最後一句之後有沒有複製新東西。只在貼上執行緒讀寫
        private static uint _ownSequence;

        // 開了剪貼簿歷程記錄：轉寫文字就留在剪貼簿（與 Windows 一般的複製相同，Win+V 第一筆就是目前的剪貼簿），
        // 原本的內容在 Win+V 第二筆；貼錯地方（例如焦點被點走，系統不會回報）時直接再按 Ctrl+V 或從 Win+V 拿回來。
        // 沒開：貼完還原原本的剪貼簿，不影響使用者。明確失敗時兩種都把文字留在剪貼簿讓使用者自己貼。
        // excludeFromHistory：不讓 Win+V 記這一段（即時模式每一句都是，整次結束後由 KeepForHistory 留一份全文）
        public static PasteStatus InjectText(string text, string writeMethod, bool excludeFromHistory)
        {
            if (string.IsNullOrEmpty(text)) return PasteStatus.Success;

            byte[] utf16 = Encoding.Unicode.GetBytes(text + "\0");

            // 使用者實體按著的修飾鍵會疊加到模擬的貼上按鍵上（例如還按著 Alt 時 Ctrl+V 變成 Ctrl+Alt+V）。
            // 組合鍵快捷鍵在按下時就觸發、即時模式的定稿隨時會到，都可能碰上，所以先等放開。
            // 一定要在動剪貼簿之前等：等待中使用者按的 Ctrl+C／Ctrl+V 才不會和轉寫文字互相蓋掉或重複貼上
            bool released = WaitUntil(delegate { return !AnyModifierHeld(); }, ModifierWaitMs, 10);
            // 等待期間前景視窗可能換了，提權判斷放在等待之後
            bool elevated = IsForegroundElevated();
            bool historyOn = IsHistoryEnabled();

            if (!TryOpenClipboardWithRetry())
            {
                return PasteStatus.ClipboardFailed;
            }

            // 先備份：寫入轉寫文字失敗時要放回去，不讓使用者的剪貼簿因為這次失敗而清空；沒開歷程記錄時貼完也用它還原
            List<ClipboardFormatData> backup;
            bool originalExcluded;
            try
            {
                backup = BackupClipboard();
                // 剪貼簿還是自己上一次寫的（即時模式的上一句，本身帶排除標記）就不算使用者的排除內容，不然每句都會被還原
                originalExcluded = GetClipboardSequenceNumber() != _ownSequence && IsExcludedFromHistory(backup);
                EmptyClipboard();
                if (!SetClipboardBytes(CF_UNICODETEXT, utf16))
                {
                    WriteBackup(backup);
                    return PasteStatus.ClipboardFailed;
                }
                if (excludeFromHistory && ExcludeFromHistoryFormat != 0) SetClipboardBytes(ExcludeFromHistoryFormat, new byte[4]);
            }
            finally
            {
                CloseClipboard();
            }
            _ownSequence = GetClipboardSequenceNumber();

            // 高權限視窗會擋模擬按鍵；修飾鍵一直沒放開；按鍵沒送出去：文字留在剪貼簿讓使用者自己貼
            if (elevated) return PasteStatus.ElevatedFallback;
            if (!released) return PasteStatus.ModifiersHeld;
            Thread.Sleep(25);
            if (!SendPasteKeys(writeMethod)) return PasteStatus.SendFailed;
            Thread.Sleep(PasteSettleMs);

            bool changed = GetClipboardSequenceNumber() != _ownSequence;
            if (!ShouldRestore(historyOn, originalExcluded, changed)) return PasteStatus.Success;
            // 還原後剪貼簿是使用者的內容，不更新 _ownSequence：即時模式結束時就不會拿全文蓋掉它
            return RestoreClipboard(backup) ? PasteStatus.Success : PasteStatus.RestoreFailed;
        }

        // 即時模式整次結束：開了歷程記錄時把這次的全文放上剪貼簿，Win+V 只多這一筆。
        // 沒開、或剪貼簿已經不是自己最後寫的（使用者在最後一句之後複製了新東西，或剛才還原了原本的內容）時不動
        public static void KeepForHistory(string text)
        {
            if (string.IsNullOrEmpty(text) || !IsHistoryEnabled()) return;
            if (GetClipboardSequenceNumber() != _ownSequence || !TryOpenClipboardWithRetry()) return;
            try
            {
                List<ClipboardFormatData> backup = BackupClipboard();
                EmptyClipboard();
                if (!SetClipboardBytes(CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0"))) WriteBackup(backup);
            }
            finally
            {
                CloseClipboard();
            }
            _ownSequence = GetClipboardSequenceNumber();
        }
    }
}
