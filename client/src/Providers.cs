using System;

namespace AirAsrClient
{
    public static class Providers
    {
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

        public static string TranscribeSingle(CloudSettings settings, byte[] wavBytes, bool useVocab, out double elapsedSeconds, out string error)
        {
            elapsedSeconds = 0;
            error = "尚未實作單次轉寫（Phase 4）";
            return "";
        }

        public static string PolishText(CloudSettings settings, string text)
        {
            return text;
        }
    }
}
