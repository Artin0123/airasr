using System;

namespace AirAsrClient
{
    public class LocalConfig
    {
        public string cloudUrl { get; set; }
        public string authToken { get; set; }
        public string dictMode { get; set; }
        public string hotkey { get; set; }
        public string writeMethod { get; set; }
        public bool sound { get; set; }
        public bool usePolish { get; set; }
        public bool useVocab { get; set; }
        public int capsuleX { get; set; }
        public int capsuleY { get; set; }

        public LocalConfig()
        {
            cloudUrl = "";
            authToken = "";
            dictMode = "single";
            hotkey = "Right Ctrl";
            writeMethod = "ctrlv";
            sound = true;
            usePolish = false;
            useVocab = false;
            capsuleX = -1;
            capsuleY = -1;
        }
    }

    public class SingleSourceConfig
    {
        public string endpoint { get; set; }
        public string key { get; set; }
        public string model { get; set; }
        public string lang { get; set; }
        public string variant { get; set; }

        public SingleSourceConfig()
        {
            endpoint = "";
            key = "";
            model = "";
            lang = "auto";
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
        public SingleSourceConfig google { get; set; }
        public SingleSourceConfig mistral { get; set; }

        public SingleSourcesGroup()
        {
            groq = new SingleSourceConfig();
            google = new SingleSourceConfig();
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
        public bool enabled { get; set; }
        public string endpoint { get; set; }
        public string key { get; set; }
        public string model { get; set; }
        public string prompt { get; set; }

        public PolishConfig()
        {
            enabled = false;
            endpoint = "";
            key = "";
            model = "";
            prompt = "";
        }
    }

    public class VocabConfig
    {
        public bool enabled { get; set; }
        public string text { get; set; }

        public VocabConfig()
        {
            enabled = false;
            text = "";
        }
    }

    public class CloudSettings
    {
        public long updatedAt { get; set; }
        public string activeSingle { get; set; }
        public SourcesContainer sources { get; set; }
        public PolishConfig polish { get; set; }
        public VocabConfig vocab { get; set; }

        public CloudSettings()
        {
            updatedAt = 0;
            activeSingle = "";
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
