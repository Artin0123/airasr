using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class LocalStore
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static string DataDir
        {
            get
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                return dir;
            }
        }

        private static string ConfigPath
        {
            get { return Path.Combine(DataDir, "local_config.json"); }
        }

        private static string CachePath
        {
            get { return Path.Combine(DataDir, "cloud_cache.json"); }
        }

        public static LocalConfig LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                {
                    return new LocalConfig();
                }
                string raw = File.ReadAllText(ConfigPath, Encoding.UTF8);
                LocalConfig cfg = Json.Deserialize<LocalConfig>(raw);
                return cfg != null ? cfg : new LocalConfig();
            }
            catch
            {
                return new LocalConfig();
            }
        }

        public static void SaveConfig(LocalConfig config)
        {
            try
            {
                string raw = Json.Serialize(config);
                File.WriteAllText(ConfigPath, raw, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        public static CloudCache LoadCloudCache()
        {
            try
            {
                if (!File.Exists(CachePath))
                {
                    return new CloudCache();
                }
                string raw = File.ReadAllText(CachePath, Encoding.UTF8);
                CloudCache cache = Json.Deserialize<CloudCache>(raw);
                if (cache == null)
                {
                    return new CloudCache();
                }
                if (cache.settings == null)
                {
                    cache.settings = new CloudSettings();
                }
                CloudClient.EnsureSettingsDefaults(cache.settings);
                return cache;
            }
            catch
            {
                return new CloudCache();
            }
        }

        public static void SaveCloudCache(CloudCache cache)
        {
            try
            {
                string raw = Json.Serialize(cache);
                File.WriteAllText(CachePath, raw, new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}
