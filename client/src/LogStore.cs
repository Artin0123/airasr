using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class LogStore
    {
        private static readonly object SyncLock = new object();
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private const long SevenDaysMs = 7L * 86400L * 1000L;

        private static string LogPath
        {
            get { return Path.Combine(LocalStore.DataDir, "logs.jsonl"); }
        }

        public static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        public static DateTime FromUnixMs(long ms)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                .AddMilliseconds(ms)
                .ToLocalTime();
        }

        public static List<LogEntry> LoadAndPrune()
        {
            lock (SyncLock)
            {
                List<LogEntry> kept = new List<LogEntry>();
                if (!File.Exists(LogPath))
                {
                    return kept;
                }

                long cutoff = NowMs() - SevenDaysMs;
                bool pruned = false;

                try
                {
                    string[] lines = File.ReadAllLines(LogPath, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i].Trim();
                        if (line.Length == 0) continue;
                        try
                        {
                            LogEntry entry = Json.Deserialize<LogEntry>(line);
                            if (entry != null && entry.timestamp >= cutoff)
                            {
                                kept.Add(entry);
                            }
                            else
                            {
                                pruned = true;
                            }
                        }
                        catch
                        {
                            pruned = true;
                        }
                    }

                    if (pruned)
                    {
                        WriteAll(kept);
                    }
                }
                catch
                {
                }

                return kept;
            }
        }

        public static void Append(LogEntry entry)
        {
            lock (SyncLock)
            {
                if (entry.timestamp <= 0)
                {
                    entry.timestamp = NowMs();
                }

                try
                {
                    File.AppendAllText(LogPath, Json.Serialize(entry) + Environment.NewLine, new UTF8Encoding(false));
                }
                catch
                {
                }
            }
        }

        public static LogStats ComputeStats(List<LogEntry> entries)
        {
            LogStats stats = new LogStats();
            for (int i = 0; i < entries.Count; i++)
            {
                LogEntry e = entries[i];
                if (string.Equals(e.type, "transcript", StringComparison.OrdinalIgnoreCase))
                {
                    stats.count += 1;
                    stats.chars += e.chars;
                    stats.duration += e.duration;
                }
            }
            return stats;
        }

        private static void WriteAll(List<LogEntry> entries)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < entries.Count; i++)
                {
                    sb.AppendLine(Json.Serialize(entries[i]));
                }
                File.WriteAllText(LogPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}
