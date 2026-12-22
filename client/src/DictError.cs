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

        private DictError(string message, string detail, bool retryable, bool seeLog)
        {
            Message = message;
            Detail = (detail ?? "").Trim();
            if (Detail == Message) Detail = "";
            Retryable = retryable;
            if (retryable) CapsuleText = message + ResendHint;
            else if (seeLog) CapsuleText = message + SeeLogHint;
            else CapsuleText = message;
        }

        public static DictError NotSynced() { return new DictError("尚未同步雲端設定", null, false, false); }
        public static DictError NoSource() { return new DictError("尚未設定轉寫來源", null, false, false); }
        public static DictError NoRealtimeSource() { return new DictError("尚未設定即時轉寫來源", null, false, false); }
        public static DictError MicFailed(string detail) { return new DictError("無法開啟麥克風", detail, false, false); }
        public static DictError Auth(string detail) { return new DictError("金鑰無效或沒有權限", detail, false, false); }
        public static DictError RateLimited(string detail) { return new DictError("服務忙碌", detail, true, false); }
        public static DictError Timeout(string detail) { return new DictError("連線逾時", detail, true, false); }
        public static DictError Network(string detail) { return new DictError("網路連線失敗", detail, true, false); }
        public static DictError Server(string detail) { return new DictError("服務暫時異常", detail, true, false); }
        public static DictError Transcribe(string detail) { return new DictError("轉寫失敗", detail, false, true); }
        public static DictError Realtime(string detail) { return new DictError("即時連線失敗", detail, false, true); }
        public static DictError PasteFailed() { return new DictError("貼上失敗，文字已留在剪貼簿", null, false, false); }
        // 傳送中按 Esc：不是錯誤，但處理方式相同，錄音留著等使用者決定
        public static DictError Cancelled() { return new DictError("已取消傳送", null, true, false); }

    }
}
