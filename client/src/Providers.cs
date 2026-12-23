using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class Providers
    {
        private static readonly HttpClient Http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(Net.TimeoutSeconds);
            return client;
        }

        public static List<string> ParseVocab(string text)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string term = lines[i].Trim();
                if (term.Length == 0 || seen.Contains(term)) continue;
                seen.Add(term);
                result.Add(term);
            }
            return result;
        }

        internal sealed class UpstreamException : Exception
        {
            public readonly DictError Error;

            public UpstreamException(DictError error) : base(error.Message)
            {
                Error = error;
            }
        }

        // 即時轉寫來源檢查，開始聽寫前與即時連線啟動時共用
        public static bool IsRealtimeSourceReady(CloudSettings settings)
        {
            RealtimeSourceConfig rt = (settings != null && settings.sources != null && settings.sources.realtime != null)
                ? settings.sources.realtime.google
                : null;
            return rt != null &&
                   !string.IsNullOrWhiteSpace(rt.endpoint) &&
                   !string.IsNullOrWhiteSpace(rt.key) &&
                   !string.IsNullOrWhiteSpace(rt.model);
        }

        // 單次轉寫前的設定檢查，聽寫開始前與重送前共用
        public static bool IsSingleSourceReady(CloudSettings settings, string providerName)
        {
            SingleSourceConfig cfg = GetSingleSource(settings, providerName);
            return cfg != null &&
                   !string.IsNullOrWhiteSpace(cfg.endpoint) &&
                   !string.IsNullOrWhiteSpace(cfg.key) &&
                   !string.IsNullOrWhiteSpace(cfg.model);
        }

        // 單次來源，順序同設定頁下拉選單；第一個是預設值
        public static readonly string[] SingleSourceNames = { "groq", "google", "mistral" };

        // 本機設定的單次來源正規化成上面其中一個，不認得的用預設值
        public static string NormalizeSingleSource(string name)
        {
            string s = (name ?? "").Trim().ToLowerInvariant();
            return Array.IndexOf(SingleSourceNames, s) >= 0 ? s : SingleSourceNames[0];
        }

        // 設定頁雲端摘要的來源部分：列出同步下來、網址金鑰模型都齊全的來源，和開始聽寫前的檢查用同一套標準
        public static string DescribeCloudSources(CloudSettings settings)
        {
            List<string> ready = new List<string>();
            foreach (string name in SingleSourceNames)
            {
                if (IsSingleSourceReady(settings, name)) ready.Add(name);
            }
            string single = ready.Count > 0 ? "單次已設定 " + string.Join("、", ready) : "單次未設定";
            string realtime = IsRealtimeSourceReady(settings) ? "即時已設定" : "即時未設定";
            return single + "，" + realtime;
        }

        // 轉寫時的例外對應到膠囊錯誤。HttpClient 逾時與使用者按 Esc 都是 OperationCanceledException（含 TaskCanceledException），
        // 用 token 是否被取消分辨；按 Esc 時連線已在本機中斷，呼叫端會丟掉這個結果
        internal static DictError ErrorFromException(Exception ex, bool cancelledByUser, string secret)
        {
            UpstreamException upstream = ex as UpstreamException;
            if (upstream != null) return upstream.Error;
            if (ex is OperationCanceledException)
            {
                return cancelledByUser
                    ? DictError.Cancelled()
                    : DictError.Timeout(string.Format("{0} 秒內沒有回應", Net.TimeoutSeconds));
            }
            if (ex is HttpRequestException || ex is WebException) return DictError.Network(DescribeException(ex, secret));
            return DictError.Transcribe(DescribeException(ex, secret));
        }

        // 例外訊息常只寫「傳送要求時發生錯誤」，真正原因（DNS、連線被拒）在 InnerException
        internal static string DescribeException(Exception ex, string secret)
        {
            StringBuilder sb = new StringBuilder();
            for (Exception cur = ex; cur != null; cur = cur.InnerException)
            {
                string msg = (cur.Message ?? "").Trim();
                if (msg.Length == 0) continue;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(msg);
            }
            return MaskSecret(sb.ToString(), secret);
        }

        // 與雲端判斷一致：空值或 "auto" 時不送語言參數
        public static bool HasExplicitLang(string lang)
        {
            return !string.IsNullOrEmpty(lang) && lang != "auto";
        }

        public static SingleSourceConfig GetSingleSource(CloudSettings settings, string name)
        {
            if (settings == null || settings.sources == null || settings.sources.single == null)
            {
                return null;
            }
            if (string.Equals(name, "groq", StringComparison.OrdinalIgnoreCase)) return settings.sources.single.groq;
            if (string.Equals(name, "google", StringComparison.OrdinalIgnoreCase)) return settings.sources.single.google;
            if (string.Equals(name, "mistral", StringComparison.OrdinalIgnoreCase)) return settings.sources.single.mistral;
            return null;
        }

        public static string TranscribeSingle(
            CloudSettings settings,
            string providerName,
            byte[] wavBytes,
            bool useVocab,
            CancellationToken cancel,
            out double elapsedSeconds,
            out DictError error)
        {
            elapsedSeconds = 0;
            error = null;

            if (settings == null)
            {
                error = DictError.NotSynced();
                return "";
            }

            string active = (providerName ?? "").Trim().ToLowerInvariant();
            if (!IsSingleSourceReady(settings, active))
            {
                error = DictError.NoSource();
                return "";
            }
            SingleSourceConfig cfg = GetSingleSource(settings, active);

            List<string> vocabTerms = (useVocab && settings.vocab != null)
                ? ParseVocab(settings.vocab.text)
                : new List<string>();

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                string text;
                if (active == "groq")
                {
                    text = TranscribeMultipart(cfg, wavBytes, vocabTerms, false, cancel);
                }
                else if (active == "mistral")
                {
                    text = TranscribeMultipart(cfg, wavBytes, vocabTerms, true, cancel);
                }
                else if (active == "google")
                {
                    text = TranscribeGoogle(settings.sources.single.google, wavBytes, vocabTerms, cancel);
                }
                else
                {
                    error = DictError.Transcribe("不支援的轉寫來源：" + active);
                    text = "";
                }
                return text ?? "";
            }
            catch (Exception ex)
            {
                error = ErrorFromException(ex, cancel.IsCancellationRequested, cfg.key);
                return "";
            }
            finally
            {
                sw.Stop();
                elapsedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 2);
            }
        }

        private static string TranscribeMultipart(
            SingleSourceConfig cfg,
            byte[] wavBytes,
            List<string> vocabTerms,
            bool isMistral,
            CancellationToken cancel)
        {
            using (MultipartFormDataContent form = new MultipartFormDataContent())
            {
                ByteArrayContent fileContent = new ByteArrayContent(wavBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(fileContent, "file", "audio.wav");
                form.Add(new StringContent(cfg.model.Trim(), Encoding.UTF8), "model");

                if (HasExplicitLang(cfg.lang))
                {
                    form.Add(new StringContent(cfg.lang, Encoding.UTF8), "language");
                }
                if (isMistral)
                {
                    for (int i = 0; i < vocabTerms.Count; i++)
                    {
                        form.Add(new StringContent(vocabTerms[i], Encoding.UTF8), "context_bias");
                    }
                }
                else
                {
                    if (vocabTerms.Count > 0)
                    {
                        form.Add(new StringContent(string.Join(", ", vocabTerms.ToArray()), Encoding.UTF8), "prompt");
                    }
                    form.Add(new StringContent("json", Encoding.UTF8), "response_format");
                }

                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, cfg.endpoint.Trim()))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.key.Trim());
                    req.Content = form;

                    using (HttpResponseMessage res = Http.SendAsync(req, cancel).GetAwaiter().GetResult())
                    {
                        string body = res.Content != null
                            ? res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                            : "";

                        if (!res.IsSuccessStatusCode)
                        {
                            throw CreateHttpError(res.StatusCode, body, cfg.key);
                        }

                        return ExtractTopLevelText(body);
                    }
                }
            }
        }

        private static string TranscribeGoogle(
            GoogleSingleSourceConfig cfg,
            byte[] wavBytes,
            List<string> vocabTerms,
            CancellationToken cancel)
        {
            string base64Audio = Convert.ToBase64String(wavBytes);

            Dictionary<string, object> transcriptionConfig = new Dictionary<string, object>();
            if (HasExplicitLang(cfg.lang))
            {
                transcriptionConfig["language_codes"] = new string[] { cfg.lang };
            }

            if (cfg.variant == "smart")
            {
                transcriptionConfig["mode"] = "smart";
            }

            if (vocabTerms.Count > 0)
            {
                transcriptionConfig["custom_vocabulary"] = vocabTerms.ToArray();
            }

            Dictionary<string, object> audioInput = new Dictionary<string, object>();
            audioInput["type"] = "audio";
            audioInput["data"] = base64Audio;
            audioInput["mime_type"] = "audio/wav";

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["model"] = cfg.model.Trim();
            payload["input"] = new object[] { audioInput };

            if (transcriptionConfig.Count > 0)
            {
                Dictionary<string, object> genConfig = new Dictionary<string, object>();
                genConfig["transcription_config"] = transcriptionConfig;
                payload["generation_config"] = genConfig;
            }

            JavaScriptSerializer serializer = Net.CreateSerializer();
            string jsonBody = serializer.Serialize(payload);

            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, cfg.endpoint.Trim()))
            {
                req.Headers.TryAddWithoutValidation("x-goog-api-key", cfg.key.Trim());
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                using (HttpResponseMessage res = Http.SendAsync(req, cancel).GetAwaiter().GetResult())
                {
                    string body = res.Content != null
                        ? res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                        : "";

                    if (!res.IsSuccessStatusCode)
                    {
                        throw CreateHttpError(res.StatusCode, body, cfg.key);
                    }

                    return ExtractGoogleInteractionsText(body);
                }
            }
        }

        public static string PolishText(CloudSettings settings, string text, CancellationToken cancel)
        {
            if (settings == null || settings.polish == null || string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            PolishConfig polish = settings.polish;
            if (string.IsNullOrWhiteSpace(polish.endpoint) ||
                string.IsNullOrWhiteSpace(polish.key) ||
                string.IsNullOrWhiteSpace(polish.model))
            {
                return text;
            }

            string baseUrl = polish.endpoint.Trim().TrimEnd('/');
            string url = baseUrl + "/chat/completions";
            string prompt = (polish.prompt ?? "").Trim();
            string content = prompt.Length > 0 ? prompt + "\n\n" + text : text;

            try
            {
                Dictionary<string, object> userMsg = new Dictionary<string, object>();
                userMsg["role"] = "user";
                userMsg["content"] = content;

                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["model"] = polish.model.Trim();
                payload["messages"] = new object[] { userMsg };

                JavaScriptSerializer serializer = Net.CreateSerializer();
                string jsonBody = serializer.Serialize(payload);

                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", polish.key.Trim());
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                    using (HttpResponseMessage res = Http.SendAsync(req, cancel).GetAwaiter().GetResult())
                    {
                        if (!res.IsSuccessStatusCode)
                        {
                            return text;
                        }

                        string body = res.Content != null
                            ? res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                            : "";

                        string polished = ExtractOpenAiChatText(body);
                        return string.IsNullOrWhiteSpace(polished) ? text : polished;
                    }
                }
            }
            catch
            {
                return text;
            }
        }

        private static string ExtractTopLevelText(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "";
            try
            {
                JavaScriptSerializer serializer = Net.CreateSerializer();
                Dictionary<string, object> root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root != null && root.ContainsKey("text") && root["text"] != null)
                {
                    return root["text"].ToString().Trim();
                }
            }
            catch
            {
            }
            return "";
        }

        private static string ExtractGoogleInteractionsText(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "";
            try
            {
                JavaScriptSerializer serializer = Net.CreateSerializer();
                Dictionary<string, object> root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("steps")) return "";

                object[] steps = root["steps"] as object[];
                if (steps == null) return "";

                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < steps.Length; i++)
                {
                    Dictionary<string, object> step = steps[i] as Dictionary<string, object>;
                    if (step == null || !step.ContainsKey("content")) continue;

                    object[] contents = step["content"] as object[];
                    if (contents == null) continue;

                    for (int j = 0; j < contents.Length; j++)
                    {
                        Dictionary<string, object> item = contents[j] as Dictionary<string, object>;
                        if (item == null) continue;

                        object typeObj;
                        object textObj;
                        if (item.TryGetValue("type", out typeObj) &&
                            string.Equals(typeObj as string, "text", StringComparison.OrdinalIgnoreCase) &&
                            item.TryGetValue("text", out textObj) &&
                            textObj != null)
                        {
                            sb.Append(textObj.ToString());
                        }
                    }
                }
                return sb.ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        private static string ExtractOpenAiChatText(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "";
            try
            {
                JavaScriptSerializer serializer = Net.CreateSerializer();
                Dictionary<string, object> root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("choices")) return "";

                object[] choices = root["choices"] as object[];
                if (choices == null || choices.Length == 0) return "";

                Dictionary<string, object> first = choices[0] as Dictionary<string, object>;
                if (first == null || !first.ContainsKey("message")) return "";

                Dictionary<string, object> msg = first["message"] as Dictionary<string, object>;
                if (msg == null || !msg.ContainsKey("content") || msg["content"] == null) return "";

                return msg["content"].ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        // 膠囊顯示依狀態碼分類的固定短句；紀錄保留「狀態碼\n上游訊息」，格式與雲端 ensureOkOrThrow 一致。
        // 429、408 與 5xx 屬於暫時性失敗，錄音會保留讓使用者重送
        internal static UpstreamException CreateHttpError(HttpStatusCode status, string body, string secret)
        {
            int code = (int)status;
            string upstream = MaskSecret(ExtractUpstreamError(body), secret);
            string detail = upstream.Length > 0 ? code + "\n" + upstream : code.ToString();

            DictError error;
            if (code == 401 || code == 403) error = DictError.Auth(detail);
            else if (code == 429) error = DictError.RateLimited(detail);
            else if (code == 408) error = DictError.Timeout(detail);
            else if (code >= 500) error = DictError.Server(detail);
            else error = DictError.Transcribe(detail);
            return new UpstreamException(error);
        }

        // 移植自雲端 src/providers.ts 的 extractUpstreamError
        public static string ExtractUpstreamError(string rawText)
        {
            string trimmed = (rawText ?? "").Trim();
            if (trimmed.Length == 0) return "";
            string fallback = trimmed.Length > 2000 ? trimmed.Substring(0, 2000) : trimmed;

            object raw;
            try
            {
                raw = Net.CreateSerializer().DeserializeObject(trimmed);
            }
            catch
            {
                return fallback;
            }

            object[] arr = raw as object[];
            if (arr != null) raw = arr.Length > 0 ? arr[0] : null;

            Dictionary<string, object> parsed = raw as Dictionary<string, object>;
            if (parsed == null) return fallback;

            object errObj;
            if (parsed.TryGetValue("error", out errObj))
            {
                string errStr = NonBlank(errObj);
                if (errStr != null) return errStr;

                Dictionary<string, object> errDict = errObj as Dictionary<string, object>;
                object msgObj;
                if (errDict != null && errDict.TryGetValue("message", out msgObj))
                {
                    string msg = NonBlank(msgObj);
                    if (msg != null) return msg;
                }
            }

            object topMsg;
            if (parsed.TryGetValue("message", out topMsg))
            {
                string msg = NonBlank(topMsg);
                if (msg != null) return msg;
            }

            object detailObj;
            if (parsed.TryGetValue("detail", out detailObj))
            {
                string detailStr = NonBlank(detailObj);
                if (detailStr != null) return detailStr;

                object[] detailArr = detailObj as object[];
                if (detailArr != null && detailArr.Length > 0)
                {
                    Dictionary<string, object> first = detailArr[0] as Dictionary<string, object>;
                    object firstMsg;
                    if (first != null && first.TryGetValue("msg", out firstMsg))
                    {
                        string msg = NonBlank(firstMsg);
                        if (msg != null) return msg;
                    }
                }
            }

            return fallback;
        }

        private static string NonBlank(object value)
        {
            string s = value as string;
            if (s == null) return null;
            s = s.Trim();
            return s.Length > 0 ? s : null;
        }

        public static string MaskSecret(string text, string secret)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(secret)) return text ?? "";
            string clean = text.Replace(secret, "***");
            string escaped = Uri.EscapeDataString(secret);
            if (!string.IsNullOrEmpty(escaped))
            {
                clean = clean.Replace(escaped, "***");
            }
            return clean;
        }
    }
}
