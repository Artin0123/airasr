using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    // 剪貼簿歷程記錄（Win+V）兜底：每次轉寫結果都留一筆在歷程記錄，而且只留最新的一筆，
    // 貼上失敗、貼到錯的地方（例如焦點被點走，系統不會回報）都能從 Win+V 第一筆拿回來。
    // 歷程記錄服務是非同步讀剪貼簿的：實測文字要停約 230 ms 才會被記下，現在的貼上流程 145 ms 就還原，所以從來不會記到。
    // 做法是放上要記的文字、等歷程記錄第一筆變成它，再刪掉之前自己留的（編號存檔，重開程式也認得；沒等到的文字下次依內容刪）；之後放回使用者的剪貼簿時加上排除標記，不會被重複記。
    // 需要 Windows 10 1809 以上並在設定開啟剪貼簿歷程記錄；關閉或系統服務異常時整個略過，行為和原本相同。
    // 只在背景貼上執行緒（STA）呼叫。
    internal static class ClipboardHistory
    {
        // 等歷程記錄記到的上限：實測約 230 ms，超過多半是使用者這時剛好複製了別的東西，或文字太大不收
        internal const int WaitMs = 1000;

        // 沒等到的文字最多記幾筆（即時模式一次可能有好幾句都沒等到）
        private const int MaxUnconfirmed = 20;

        // 存在執行檔旁邊：歷程記錄項目的編號在不同程式、重開程式後都一樣（實測），重開機時 Win+V 本來就會清空
        public sealed class State
        {
            public string lastId { get; set; }              // 上一筆自己留的
            public List<string> unconfirmed { get; set; }   // 放上去了但沒等到記錄的文字，Win+V 可能晚一點才記下

            public State()
            {
                lastId = null;
                unconfirmed = new List<string>();
            }
        }

        private static bool _unsupported;
        private static State _state;

        private static string StatePath
        {
            get { return Path.Combine(LocalStore.DataDir, "clipboard_history.json"); }
        }

        private static State LoadState()
        {
            if (_state != null) return _state;
            try
            {
                if (File.Exists(StatePath))
                {
                    _state = new JavaScriptSerializer().Deserialize<State>(File.ReadAllText(StatePath, Encoding.UTF8));
                }
            }
            catch
            {
            }
            if (_state == null) _state = new State();
            if (_state.unconfirmed == null) _state.unconfirmed = new List<string>();
            return _state;
        }

        private static void SaveState()
        {
            try
            {
                File.WriteAllText(StatePath, new JavaScriptSerializer().Serialize(_state), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        // 沒等到的文字記下來，下次成功時依內容刪掉。重複的只記一次，超過上限丟掉最舊的
        internal static void AddUnconfirmed(List<string> list, string text)
        {
            if (string.IsNullOrEmpty(text) || list.Contains(text)) return;
            list.Add(text);
            while (list.Count > MaxUnconfirmed) list.RemoveAt(0);
        }

        // 這次記到的是 keepId：刪掉上一筆自己留的，以及內容與沒等到的文字完全相同的（使用者剛好自己複製了一字不差的同一段，也會被刪）
        internal static bool ShouldDelete(string id, string text, string keepId, string lastId, List<string> unconfirmed)
        {
            if (id == keepId) return false;
            if (lastId != null && id == lastId) return true;
            return text != null && unconfirmed.Contains(text);
        }

        public static bool IsEnabled()
        {
            if (_unsupported) return false;
            try
            {
                return Windows.ApplicationModel.DataTransfer.Clipboard.IsHistoryEnabled();
            }
            catch
            {
                // 剪貼簿歷程服務停用或異常：之後都不再試
                _unsupported = true;
                return false;
            }
        }

        // 剪貼簿上已經是 text（由呼叫端放好）：等歷程記錄第一筆是它，再刪掉之前自己留的。回傳是否記到
        public static bool KeepLatest(string text)
        {
            if (_unsupported) return false;
            State state = LoadState();
            try
            {
                string id = WaitForTop(text, WaitMs);
                if (id == null)
                {
                    // 例如這時使用者剛好複製了別的東西：之前留的先不動，下次成功時一起清
                    AddUnconfirmed(state.unconfirmed, text);
                    SaveState();
                    return false;
                }
                DeleteOld(id, state);
                state.lastId = id;
                state.unconfirmed.Clear();
                SaveState();
                return true;
            }
            catch
            {
                AddUnconfirmed(state.unconfirmed, text);
                SaveState();
                return false;
            }
        }

        private static string WaitForTop(string text, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                List<Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem> items = Items();
                if (items.Count > 0 && TextOf(items[0]) == text) return items[0].Id;
                if (sw.ElapsedMilliseconds >= timeoutMs) return null;
                Thread.Sleep(10);
            }
        }

        private static void DeleteOld(string keepId, State state)
        {
            bool byText = state.unconfirmed.Count > 0;
            foreach (Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem it in Items())
            {
                // 沒有要比對內容時不讀文字，省下每筆一次的呼叫
                string text = byText ? TextOf(it) : null;
                if (ShouldDelete(it.Id, text, keepId, state.lastId, state.unconfirmed))
                {
                    Windows.ApplicationModel.DataTransfer.Clipboard.DeleteItemFromHistory(it);
                }
            }
        }

        private static List<Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem> Items()
        {
            Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResult r =
                Wait(Windows.ApplicationModel.DataTransfer.Clipboard.GetHistoryItemsAsync());
            List<Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem> list =
                new List<Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem>();
            if (r.Status != Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResultStatus.Success) return list;
            foreach (Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem it in r.Items) list.Add(it);
            return list;
        }

        private static string TextOf(Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem it)
        {
            if (!it.Content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return null;
            return Wait(it.Content.GetTextAsync());
        }

        // 不用 AsTask（要另外引用 SDK 的 Windows.winmd）：這些呼叫都在幾毫秒內完成，直接等狀態改變
        private static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (op.Status == Windows.Foundation.AsyncStatus.Started)
            {
                if (sw.ElapsedMilliseconds > 2000)
                {
                    op.Cancel();
                    throw new TimeoutException("clipboard history call timed out");
                }
                Thread.Sleep(1);
            }
            if (op.Status != Windows.Foundation.AsyncStatus.Completed)
            {
                throw new InvalidOperationException("clipboard history call " + op.Status);
            }
            return op.GetResults();
        }
    }
}
