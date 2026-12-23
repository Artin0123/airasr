using System;

namespace AirAsrClient
{
    public class LocalConfig
    {
        public string cloudUrl { get; set; }
        public string authToken { get; set; }
        public string dictMode { get; set; }
        public string singleSource { get; set; }
        public string hotkey { get; set; }
        public string writeMethod { get; set; }
        public bool sound { get; set; }
        public bool usePolish { get; set; }
        public bool useVocab { get; set; }
        // 膠囊在所在螢幕工作區內的相對位置（0～1），小於 0 用預設位置
        public double capsuleRelX { get; set; }
        public double capsuleRelY { get; set; }

        public LocalConfig()
        {
            cloudUrl = "";
            authToken = "";
            dictMode = "single";
            singleSource = "groq";
            hotkey = "Right Ctrl";
            writeMethod = "ctrlv";
            sound = true;
            usePolish = false;
            useVocab = false;
            capsuleRelX = -1;
            capsuleRelY = -1;
        }
    }

    public class SingleSourceConfig
    {
        public string endpoint { get; set; }
        public string key { get; set; }
        public string model { get; set; }
        public string lang { get; set; }

        public SingleSourceConfig()
        {
            endpoint = "";
            key = "";
            model = "";
            lang = "auto";
        }
    }

    public class GoogleSingleSourceConfig : SingleSourceConfig
    {
        public string variant { get; set; }

        public GoogleSingleSourceConfig()
        {
            variant = "verbatim";
        }
    }

    public class RealtimeSourceConfig
    {
        public string endpoint { get; set; }
        public string key { get; set; }
        public string model { get; set; }
        public string lang { get; set; }

        public RealtimeSourceConfig()
        {
            endpoint = "";
            key = "";
            model = "";
            lang = "auto";
        }
    }

    public class SingleSourcesGroup
    {
        public SingleSourceConfig groq { get; set; }
        public GoogleSingleSourceConfig google { get; set; }
        public SingleSourceConfig mistral { get; set; }

        public SingleSourcesGroup()
        {
            groq = new SingleSourceConfig();
            google = new GoogleSingleSourceConfig();
            mistral = new SingleSourceConfig();
        }
    }

    public class RealtimeSourcesGroup
    {
        public RealtimeSourceConfig google { get; set; }

        public RealtimeSourcesGroup()
        {
            google = new RealtimeSourceConfig();
        }
    }

    public class SourcesContainer
    {
        public SingleSourcesGroup single { get; set; }
        public RealtimeSourcesGroup realtime { get; set; }

        public SourcesContainer()
        {
            single = new SingleSourcesGroup();
            realtime = new RealtimeSourcesGroup();
        }
    }

    public class PolishConfig
    {
        public string endpoint { get; set; }
        public string key { get; set; }
        public string model { get; set; }
        public string prompt { get; set; }

        public PolishConfig()
        {
            endpoint = "";
            key = "";
            model = "";
            prompt = "";
        }
    }

    public class VocabConfig
    {
        public string text { get; set; }

        public VocabConfig()
        {
            text = "";
        }
    }

    public class CloudSettings
    {
        public SourcesContainer sources { get; set; }
        public PolishConfig polish { get; set; }
        public VocabConfig vocab { get; set; }

        public CloudSettings()
        {
            sources = new SourcesContainer();
            polish = new PolishConfig();
            vocab = new VocabConfig();
        }
    }

    public class CloudCache
    {
        public long syncedAt { get; set; }
        public CloudSettings settings { get; set; }

        public CloudCache()
        {
            syncedAt = 0;
            settings = new CloudSettings();
        }
    }

    public class LogEntry
    {
        public long timestamp { get; set; }
        public string type { get; set; }
        public string source { get; set; }
        public string mode { get; set; }
        public string app { get; set; }
        public double duration { get; set; }
        public double elapsed { get; set; }
        public int chars { get; set; }
        public string summary { get; set; }
        public string detail { get; set; }
        // 同一次聽寫共用的編號（開始時間的 Unix 毫秒）；即時模式一次會有多句，統計以此算成一次
        public long session { get; set; }
        // 這筆是把先前傳送失敗的錄音重送後的結果
        public bool resent { get; set; }

        public LogEntry()
        {
            type = "info";
            source = "";
            mode = "";
            app = "";
            summary = "";
            detail = "";
        }
    }

    public class LogStats
    {
        public int count { get; set; }
        public int chars { get; set; }
        public double duration { get; set; }
    }
}
