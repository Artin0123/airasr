using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class CloudClient
    {
        private class SettingsResponseEnvelope
        {
            public bool ok { get; set; }
            public string code { get; set; }
            public string message { get; set; }
            public CloudSettings settings { get; set; }
        }

        private static readonly HttpClient Http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            return client;
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 16 * 1024 * 1024;
            return serializer;
        }

        public static CloudCache SyncSettings(string cloudUrl, string authToken, out string error)
        {
            error = null;
            string baseUrl = (cloudUrl ?? "").Trim().TrimEnd('/');
            string token = (authToken ?? "").Trim();

            if (string.IsNullOrEmpty(baseUrl))
            {
                error = "請填寫雲端網址";
                return null;
            }
            if (string.IsNullOrEmpty(token))
            {
                error = "請填寫連線密碼";
                return null;
            }
            if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                baseUrl = "https://" + baseUrl;
            }

            Uri uri;
            if (!Uri.TryCreate(baseUrl + "/api/settings", UriKind.Absolute, out uri))
            {
                error = "雲端網址格式錯誤";
                return null;
            }

            try
            {
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                    using (HttpResponseMessage res = Http.SendAsync(req).GetAwaiter().GetResult())
                    {
                        string body = res.Content != null
                            ? res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                            : "";

                        if (!res.IsSuccessStatusCode)
                        {
                            error = MapSyncHttpError(res.StatusCode, body);
                            return null;
                        }

                        JavaScriptSerializer serializer = CreateSerializer();
                        SettingsResponseEnvelope env = serializer.Deserialize<SettingsResponseEnvelope>(body);
                        if (env == null || !env.ok || env.settings == null)
                        {
                            error = env != null && !string.IsNullOrWhiteSpace(env.message)
                                ? env.message.Trim()
                                : "雲端回傳格式無效";
                            return null;
                        }

                        EnsureSettingsDefaults(env.settings);

                        CloudCache cache = new CloudCache();
                        cache.syncedAt = LogStore.NowMs();
                        cache.settings = env.settings;
                        return cache;
                    }
                }
            }
            catch (TaskCanceledException)
            {
                error = "連線逾時，請確認網路與網址";
                return null;
            }
            catch (HttpRequestException)
            {
                error = "網路連線失敗，請檢查網址與網路";
                return null;
            }
            catch (WebException)
            {
                error = "網路連線失敗，請檢查網址與網路";
                return null;
            }
            catch (Exception ex)
            {
                error = Providers.MaskSecret(ex.Message, token);
                if (string.IsNullOrWhiteSpace(error))
                {
                    error = "同步設定失敗";
                }
                return null;
            }
        }

        private static string MapSyncHttpError(HttpStatusCode status, string body)
        {
            int code = (int)status;
            if (code == 401 || code == 403) return "連線密碼錯誤或無權限";
            if (code == 429) return "服務忙碌（429），請稍後再試";

            string serverMsg = TryExtractMessage(body);
            if (!string.IsNullOrWhiteSpace(serverMsg))
            {
                return serverMsg;
            }
            return string.Format("伺服器回應錯誤 ({0})", code);
        }

        private static string TryExtractMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            try
            {
                JavaScriptSerializer serializer = CreateSerializer();
                SettingsResponseEnvelope env = serializer.Deserialize<SettingsResponseEnvelope>(body);
                if (env != null && !string.IsNullOrWhiteSpace(env.message))
                {
                    return env.message.Trim();
                }
            }
            catch
            {
            }
            return "";
        }

        public static void EnsureSettingsDefaults(CloudSettings s)
        {
            if (s == null) return;
            if (s.activeSingle == null) s.activeSingle = "";
            if (s.sources == null) s.sources = new SourcesContainer();
            if (s.sources.single == null) s.sources.single = new SingleSourcesGroup();
            if (s.sources.single.groq == null) s.sources.single.groq = new SingleSourceConfig();
            if (s.sources.single.google == null) s.sources.single.google = new SingleSourceConfig();
            if (s.sources.single.mistral == null) s.sources.single.mistral = new SingleSourceConfig();
            if (s.sources.realtime == null) s.sources.realtime = new RealtimeSourcesGroup();
            if (s.sources.realtime.google == null) s.sources.realtime.google = new RealtimeSourceConfig();
            if (s.polish == null) s.polish = new PolishConfig();
            if (s.vocab == null) s.vocab = new VocabConfig();
            if (s.vocab.text == null) s.vocab.text = "";
        }
    }
}
