using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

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
        RestoreFailed       // 已貼上，但剪貼簿一直被占用，原本的內容沒放回去：剪貼簿現在是轉寫文字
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

        // 把 text 放上剪貼簿（不還原）。呼叫前剪貼簿必須已經關閉
        private static bool PutText(string text)
        {
            if (!TryOpenClipboardWithRetry()) return false;
            try
            {
                EmptyClipboard();
                return SetClipboardBytes(CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0"));
            }
            finally
            {
                CloseClipboard();
            }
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

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        // 貼上後等目標程式讀走剪貼簿的時間
        private const int PasteSettleMs = 120;

        // historyText：要留在剪貼簿歷程記錄（Win+V）第一筆的文字，貼上成功與否都留，貼錯地方時可以從那裡拿回來
        public static PasteStatus InjectText(string text, string writeMethod, string historyText)
        {
            if (string.IsNullOrEmpty(text)) return PasteStatus.Success;

            byte[] utf16 = Encoding.Unicode.GetBytes(text + "\0");

            // 使用者實體按著的修飾鍵會疊加到模擬的貼上按鍵上（例如還按著 Alt 時 Ctrl+V 變成 Ctrl+Alt+V）。
            // 組合鍵快捷鍵在按下時就觸發、即時模式的定稿隨時會到，都可能碰上，所以先等放開。
            // 一定要在動剪貼簿之前等：等待中使用者按的 Ctrl+C／Ctrl+V 才不會和轉寫文字互相蓋掉或重複貼上
            bool released = WaitUntil(delegate { return !AnyModifierHeld(); }, ModifierWaitMs, 10);
            // 等待期間前景視窗可能換了，提權判斷放在等待之後
            bool elevated = IsForegroundElevated();

            if (!TryOpenClipboardWithRetry())
            {
                return PasteStatus.ClipboardFailed;
            }

            // 一律先備份：寫入轉寫文字失敗時要放回去，不讓使用者的剪貼簿因為這次失敗而清空。
            // 文字要留在剪貼簿的情況（提權視窗、修飾鍵沒放開、按鍵送不出去）只是不還原
            List<ClipboardFormatData> backup;
            try
            {
                backup = BackupClipboard();
                EmptyClipboard();
                if (!SetClipboardBytes(CF_UNICODETEXT, utf16))
                {
                    WriteBackup(backup);
                    return PasteStatus.ClipboardFailed;
                }
            }
            finally
            {
                CloseClipboard();
            }
            // 還原前剪貼簿若被別人改過（使用者在等待中複製了新東西），就不還原，以免蓋掉
            uint ours = GetClipboardSequenceNumber();

            // 文字留在剪貼簿讓使用者自己貼（高權限視窗會擋模擬按鍵；修飾鍵一直沒放開；按鍵沒送出去），歷程記錄也留這段
            PasteStatus failed = PasteStatus.Success;
            if (elevated) failed = PasteStatus.ElevatedFallback;
            else if (!released) failed = PasteStatus.ModifiersHeld;
            else
            {
                Thread.Sleep(25);
                if (!SendPasteKeys(writeMethod)) failed = PasteStatus.SendFailed;
            }
            if (failed != PasteStatus.Success)
            {
                if (ClipboardHistory.IsEnabled()) ClipboardHistory.KeepLatest(text);
                return failed;
            }

            Thread.Sleep(PasteSettleMs);
            if (ClipboardHistory.IsEnabled() && GetClipboardSequenceNumber() == ours)
            {
                // 即時模式歷程記錄留這次的全文：貼完這一句再換成全文，讓歷程記錄記下
                string keep = string.IsNullOrEmpty(historyText) ? text : historyText;
                bool placed = keep == text || PutText(keep);
                if (placed)
                {
                    if (keep != text) ours = GetClipboardSequenceNumber();
                    ClipboardHistory.KeepLatest(keep);
                }
            }

            if (GetClipboardSequenceNumber() == ours && !RestoreClipboard(backup)) return PasteStatus.RestoreFailed;
            return PasteStatus.Success;
        }
    }
}
