using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AirAsrClient
{
    public static class LogStore
    {
        private static readonly object SyncLock = new object();
        private static readonly JavaScriptSerializer Json = Net.CreateSerializer();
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

        // 次數以「一次聽寫」為單位：即時模式同一次的多句共用 session，只算一次
        public static LogStats ComputeStats(List<LogEntry> entries)
        {
            LogStats stats = new LogStats();
            HashSet<long> sessions = new HashSet<long>();
            for (int i = 0; i < entries.Count; i++)
            {
                LogEntry e = entries[i];
                if (!IsTranscript(e)) continue;
                stats.chars += e.chars;
                stats.duration += e.duration;
                if (sessions.Add(e.session))
                {
                    stats.count += 1;
                }
            }
            return stats;
        }

        public static string FormatStats(LogStats stats)
        {
            if (stats.count == 0) return "最近 7 天還沒有聽寫紀錄";
            return string.Format(
                "最近 7 天聽寫 {0} 次，共 {1}、{2} 字",
                stats.count,
                FormatDuration(stats.duration),
                stats.chars.ToString("#,0", CultureInfo.InvariantCulture));
        }

        // 最多兩個單位，最大單位是小時：不到 1 分鐘保留一位小數（3.2 秒），
        // 不到 1 小時為「分 秒」（3 分 5 秒），1 小時以上捨入到分鐘為「小時 分」（1 小時 2 分）；為 0 的單位省略
        public static string FormatDuration(double seconds)
        {
            if (seconds < 0) seconds = 0;
            if (seconds < 59.95)
            {
                return seconds.ToString("0.#", CultureInfo.InvariantCulture) + " 秒";
            }

            long totalSec = (long)Math.Round(seconds);
            if (totalSec < 3600)
            {
                return JoinUnits(totalSec / 60, "分", totalSec % 60, "秒");
            }

            long totalMin = (long)Math.Round(seconds / 60.0);
            return JoinUnits(totalMin / 60, "小時", totalMin % 60, "分");
        }

        private static string JoinUnits(long major, string majorUnit, long minor, string minorUnit)
        {
            string text = major + " " + majorUnit;
            return minor > 0 ? text + " " + minor + " " + minorUnit : text;
        }

        // 紀錄分頁的全文，照時間由上往下，最新的在最下面。即時模式同一次的多句合成一段：一行標題，底下依序列出每一句
        // 同一次的各句不一定相鄰（中間可能夾著貼上失敗之類的錯誤），所以先依 session 收集，
        // 整段放在這次最後一句的位置；錯誤與其他紀錄照時間排在各自的位置
        public static string FormatEntries(List<LogEntry> entries)
        {
            Dictionary<long, List<LogEntry>> sessions = new Dictionary<long, List<LogEntry>>();
            for (int k = 0; k < entries.Count; k++)
            {
                LogEntry e = entries[k];
                if (!IsTranscript(e) || !IsRealtime(e)) continue;
                List<LogEntry> list;
                if (!sessions.TryGetValue(e.session, out list))
                {
                    list = new List<LogEntry>();
                    sessions[e.session] = list;
                }
                list.Add(e);
            }

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < entries.Count; i++)
            {
                LogEntry e = entries[i];
                if (IsTranscript(e) && IsRealtime(e))
                {
                    List<LogEntry> group = sessions[e.session];
                    if (ReferenceEquals(e, group[group.Count - 1])) AppendRealtimeGroup(sb, group);
                }
                else if (IsTranscript(e))
                {
                    StringBuilder head = new StringBuilder();
                    head.Append(e.resent ? "重送單次聽寫 " : "單次聽寫 ").Append(FormatDuration(e.duration));
                    if (!string.IsNullOrEmpty(e.source))
                    {
                        head.Append("，由 ").Append(SourceName(e.source)).Append(" 處理 ").Append(FormatDuration(e.elapsed));
                    }
                    AppendApp(head, e.app);
                    AppendHeader(sb, e.timestamp, head.ToString());
                    AppendIndented(sb, e.detail);
                }
                else if (string.Equals(e.type, "error", StringComparison.OrdinalIgnoreCase))
                {
                    AppendHeader(sb, e.timestamp, e.summary);
                    AppendIndented(sb, e.detail);
                }
                else
                {
                    AppendHeader(sb, e.timestamp, e.summary);
                    AppendIndented(sb, e.detail);
                }
            }
            return sb.ToString();
        }

        // group 依時間先後排列（紀錄檔本來就是這個順序）
        private static void AppendRealtimeGroup(StringBuilder sb, List<LogEntry> group)
        {
            LogEntry head = group[0];
            double duration = 0;
            for (int k = 0; k < group.Count; k++) duration += group[k].duration;

            StringBuilder line = new StringBuilder();
            line.Append("即時聽寫 ").Append(FormatDuration(duration));
            if (!string.IsNullOrEmpty(head.source))
            {
                line.Append("，由 ").Append(SourceName(head.source)).Append(" 轉寫");
            }
            AppendApp(line, head.app);
            AppendHeader(sb, head.timestamp, line.ToString());
            for (int k = 0; k < group.Count; k++)
            {
                AppendIndented(sb, group[k].detail);
            }
        }

        private static void AppendHeader(StringBuilder sb, long timestamp, string text)
        {
            sb.AppendLine(string.Format("[{0:MM-dd HH:mm:ss}] {1}", FromUnixMs(timestamp), text));
        }

        private static void AppendApp(StringBuilder sb, string app)
        {
            if (!string.IsNullOrEmpty(app)) sb.Append("，貼到 ").Append(app);
        }

        private static void AppendIndented(StringBuilder sb, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                sb.AppendLine("  " + lines[i]);
            }
        }

        private static string SourceName(string source)
        {
            string s = (source ?? "").Trim().ToLowerInvariant();
            if (s == "groq") return "Groq";
            if (s == "google") return "Google";
            if (s == "mistral") return "Mistral";
            return source;
        }

        private static bool IsTranscript(LogEntry e)
        {
            return string.Equals(e.type, "transcript", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRealtime(LogEntry e)
        {
            return string.Equals(e.mode, "realtime", StringComparison.OrdinalIgnoreCase);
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
