using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class LocalStore
    {
        private static readonly JavaScriptSerializer Json = Net.CreateSerializer();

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
                if (cfg == null) return new LocalConfig();
                string oldHotkey = cfg.hotkey;
                if (ResetInvalidHotkey(cfg))
                {
                    LogEntry entry = new LogEntry();
                    entry.summary = string.Format("快捷鍵「{0}」不符合目前規則，已改回「{1}」", oldHotkey, cfg.hotkey);
                    LogStore.Append(entry);
                }
                return cfg;
            }
            catch
            {
                return new LocalConfig();
            }
        }

        // 設定檔是一般 JSON 檔、可能被手動改壞：讀進來的快捷鍵不符合規則時改回預設值；有改動時回傳 true
        internal static bool ResetInvalidHotkey(LocalConfig cfg)
        {
            if (HotkeyManager.Validate(HotkeyManager.ParseHotkey(cfg.hotkey)) == null) return false;
            cfg.hotkey = new LocalConfig().hotkey;
            return true;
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
