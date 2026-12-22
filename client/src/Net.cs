using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class Net
    {
        // 所有對外網路等待共用。雲端 src/providers.ts 是 20 秒，但從收完音檔才開始計時；
        // 客戶端直接上傳音檔，計時包含上傳這一段，所以多留 10 秒
        public const int TimeoutSeconds = 30;

        // 最大的 JSON 是 60 秒錄音轉 base64 後的 Google 請求，約 2.6MB
        private const int MaxJsonLength = 16 * 1024 * 1024;

        public static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = MaxJsonLength;
            return serializer;
        }
    }
}
