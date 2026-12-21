using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class Providers
    {
        private static readonly HttpClient TranscribeHttp = CreateHttpClient(60);
        private static readonly HttpClient PolishHttp = CreateHttpClient(20);

        private static HttpClient CreateHttpClient(int timeoutSeconds)
        {
            HttpClient client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
            return client;
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 64 * 1024 * 1024;
            return serializer;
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
            out double elapsedSeconds,
            out string error)
        {
            elapsedSeconds = 0;
            error = null;

            if (settings == null)
            {
                error = "尚未同步雲端設定";
                return "";
            }

            string active = (providerName ?? "").Trim().ToLowerInvariant();
            SingleSourceConfig cfg = GetSingleSource(settings, active);
            if (cfg == null ||
                string.IsNullOrWhiteSpace(cfg.endpoint) ||
                string.IsNullOrWhiteSpace(cfg.key) ||
                string.IsNullOrWhiteSpace(cfg.model))
            {
                error = "尚未設定轉寫來源";
                return "";
            }

            List<string> vocabTerms = (useVocab && settings.vocab != null)
                ? ParseVocab(settings.vocab.text)
                : new List<string>();

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                string text;
                if (active == "groq")
                {
                    text = TranscribeMultipart(cfg, wavBytes, vocabTerms, false, out error);
                }
                else if (active == "mistral")
                {
                    text = TranscribeMultipart(cfg, wavBytes, vocabTerms, true, out error);
                }
                else if (active == "google")
                {
                    text = TranscribeGoogle(cfg, wavBytes, vocabTerms, out error);
                }
                else
                {
                    error = "不支援的轉寫來源：" + active;
                    text = "";
                }
                return text ?? "";
            }
            catch (TaskCanceledException)
            {
                error = "連線逾時，請稍後再試";
                return "";
            }
            catch (HttpRequestException)
            {
                error = "網路連線失敗";
                return "";
            }
            catch (WebException)
            {
                error = "網路連線失敗";
                return "";
            }
            catch (Exception ex)
            {
                error = MaskSecret("轉寫失敗：" + ex.Message, cfg.key);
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
            out string error)
        {
            error = null;
            using (MultipartFormDataContent form = new MultipartFormDataContent())
            {
                ByteArrayContent fileContent = new ByteArrayContent(wavBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(fileContent, "file", "audio.wav");
                form.Add(new StringContent(cfg.model.Trim(), Encoding.UTF8), "model");

                if (!string.IsNullOrWhiteSpace(cfg.lang) &&
                    !string.Equals(cfg.lang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                {
                    form.Add(new StringContent(cfg.lang.Trim(), Encoding.UTF8), "language");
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

                    using (HttpResponseMessage res = TranscribeHttp.SendAsync(req).GetAwaiter().GetResult())
                    {
                        string body = res.Content != null
                            ? res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                            : "";

                        if (!res.IsSuccessStatusCode)
                        {
                            error = MapHttpError(res.StatusCode, body, cfg.key);
                            return "";
                        }

                        return ExtractTopLevelText(body);
                    }
                }
            }
        }

        private static string TranscribeGoogle(
            SingleSourceConfig cfg,
            byte[] wavBytes,
            List<string> vocabTerms,
            out string error)
        {
            error = null;
            string base64Audio = Convert.ToBase64String(wavBytes);

            Dictionary<string, object> transcriptionConfig = new Dictionary<string, object>();
            if (!string.IsNullOrWhiteSpace(cfg.lang) &&
                !string.Equals(cfg.lang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            {
                transcriptionConfig["language_codes"] = new string[] { cfg.lang.Trim() };
            }

            if (string.Equals((cfg.variant ?? "").Trim(), "smart", StringComparison.OrdinalIgnoreCase))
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

            JavaScriptSerializer serializer = CreateSerializer();
            string jsonBody = serializer.Serialize(payload);

            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, cfg.endpoint.Trim()))
            {
                req.Headers.TryAddWithoutValidation("x-goog-api-key", cfg.key.Trim());
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                using (HttpResponseMessage res = TranscribeHttp.SendAsync(req).GetAwaiter().GetResult())
                {
                    string body = res.Content != null
                        ? res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                        : "";

                    if (!res.IsSuccessStatusCode)
                    {
                        error = MapHttpError(res.StatusCode, body, cfg.key);
                        return "";
                    }

                    return ExtractGoogleInteractionsText(body);
                }
            }
        }

        public static string PolishText(CloudSettings settings, string text)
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

                JavaScriptSerializer serializer = CreateSerializer();
                string jsonBody = serializer.Serialize(payload);

                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", polish.key.Trim());
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                    using (HttpResponseMessage res = PolishHttp.SendAsync(req).GetAwaiter().GetResult())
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
                JavaScriptSerializer serializer = CreateSerializer();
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
                JavaScriptSerializer serializer = CreateSerializer();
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
                JavaScriptSerializer serializer = CreateSerializer();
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

        private static string MapHttpError(HttpStatusCode status, string body, string secret)
        {
            int code = (int)status;
            if (code == 401 || code == 403) return "金鑰無效或無權限";
            if (code == 429) return "服務忙碌（429），請稍後再試";

            string snippet = (body ?? "").Trim();
            if (snippet.Length > 120) snippet = snippet.Substring(0, 120);
            snippet = MaskSecret(snippet, secret);

            if (code == 400 || code == 413 || code == 422)
            {
                return snippet.Length > 0 ? "請求格式錯誤：" + snippet : "請求參數或音訊格式錯誤";
            }
            return snippet.Length > 0 ? "上游服務錯誤：" + snippet : string.Format("上游服務錯誤 ({0})", code);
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
