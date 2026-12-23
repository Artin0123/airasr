namespace AirAsrClient
{
    // 聽寫錯誤：膠囊只顯示固定短句（不隨上游訊息變長），原始細節只寫進紀錄。
    // 新增種類時一律寫成這裡的 public static 工廠方法：測試用反射找出全部工廠，檢查每一句都放得進固定寬度的錯誤膠囊。
    public sealed class DictError
    {
        // 這種膠囊不會自動消失，所以兩個選擇都要寫出來；放棄用點膠囊而不是 Esc（Esc 全域偵測，容易誤觸）
        private const string ResendHint = "，按快捷鍵重送，點此放棄";
        private const string SeeLogHint = "，詳情見紀錄";

        // 送出失敗的錄音一律保留到送出成功或使用者放棄為止。不是暫時性的錯誤先顯示原因 5 秒，之後換成這句
        public const string KeptCapsuleText = "錄音已保留" + ResendHint;

        // 紀錄裡的錯誤句（不含「按快捷鍵重送」這類只對當下有意義的提示）
        public readonly string Message;
        // 膠囊顯示的句子
        public readonly string CapsuleText;
        // 只寫進紀錄的細節；空字串表示沒有比 Message 更多的資訊
        public readonly string Detail;
        // 暫時性失敗：膠囊直接停在「…，按快捷鍵重送，點此放棄」；其他錯誤先顯示原因，錄音一樣保留
        public readonly bool Retryable;

        private DictError(string message, string detail, bool retryable, string capsuleText)
        {
            Message = message;
            Detail = (detail ?? "").Trim();
            if (Detail == Message) Detail = "";
            Retryable = retryable;
            CapsuleText = capsuleText;
        }

        // 一般錯誤：只顯示原因
        private static DictError Plain(string message, string detail)
        {
            return new DictError(message, detail, false, message);
        }

        // 原因在紀錄裡：膠囊提示去看紀錄
        private static DictError SeeLog(string message, string detail)
        {
            return new DictError(message, detail, false, message + SeeLogHint);
        }

        // 暫時性失敗：錄音保留，膠囊停在「…，按快捷鍵重送，點此放棄」
        private static DictError Resendable(string message, string detail)
        {
            return new DictError(message, detail, true, message + ResendHint);
        }

        public static DictError NotSynced() { return Plain("尚未同步雲端設定", null); }
        public static DictError NoSource() { return Plain("尚未設定轉寫來源", null); }
        public static DictError NoRealtimeSource() { return Plain("尚未設定即時轉寫來源", null); }
        public static DictError MicFailed(string detail) { return Plain("無法開啟麥克風", detail); }
        public static DictError Auth(string detail) { return Plain("金鑰無效或沒有權限", detail); }
        public static DictError RateLimited(string detail) { return Resendable("服務忙碌", detail); }
        public static DictError Timeout(string detail) { return Resendable("連線逾時", detail); }
        public static DictError Network(string detail) { return Resendable("網路連線失敗", detail); }
        public static DictError Server(string detail) { return Resendable("服務暫時異常", detail); }
        public static DictError Transcribe(string detail) { return SeeLog("轉寫失敗", detail); }
        public static DictError Realtime(string detail) { return SeeLog("即時連線失敗", detail); }
        // 貼上失敗不另外保留：文字在剪貼簿（與剪貼簿歷程記錄第一筆），轉寫紀錄裡也有全文
        public static DictError PasteFailed(string detail) { return Plain("貼上失敗，文字已留在剪貼簿", detail); }
        public static DictError PasteClipboardFailed(string detail) { return Plain("貼上失敗，剪貼簿無法使用", detail); }
        // 傳送中按 Esc：不是錯誤，但處理方式相同，錄音留著等使用者決定
        public static DictError Cancelled() { return Resendable("已取消傳送", null); }

        // 貼上明確失敗的原因。參數不是字串，所以不是 public（反射測試只呼叫 public 工廠）
        internal static DictError FromPaste(PasteStatus status)
        {
            switch (status)
            {
                case PasteStatus.ClipboardFailed:
                    return PasteClipboardFailed("剪貼簿被其他程式占用或無法寫入，原本的剪貼簿內容沒有變動；文字可從紀錄分頁複製");
                case PasteStatus.ElevatedFallback:
                    return PasteFailed("目標視窗以系統管理員權限執行，無法模擬按鍵");
                case PasteStatus.ModifiersHeld:
                    return PasteFailed(string.Format(
                        "Ctrl、Shift、Alt 或 Win 超過 {0} 秒沒有放開", PasteInjector.ModifierWaitMs / 1000));
                default:
                    return PasteFailed("系統拒絕模擬按鍵（例如鎖定畫面或 UAC 視窗在前景）");
            }
        }
    }
}
