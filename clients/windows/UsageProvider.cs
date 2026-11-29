using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using JsonMap = System.Collections.Generic.Dictionary<string, object>;

internal static class UsageProvider
{
    private const int MaxSessionBytes = 2 * 1024 * 1024;
    private const int MaxSessionScanBytes = 8 * 1024 * 1024;
    private const int MaxJsonFileBytes = 64 * 1024;
    private const int MaxCandidateFiles = 32;

    private sealed class CodexSessionSnapshot
    {
        public JsonMap Codex = EmptyCodex();
        public string Model;
        public double? ContextUsed;
        public int TasksTotal;
        public int TasksDone;
        public bool TaskRunning;
        public double? LastDurationMs;
        public bool HasUsage;
        public string SessionTimestamp;
        public DateTimeOffset? SessionTimeUtc;

        public bool HasRates;
        public bool IsPrimaryBucket;
        public double? FiveHourUsed;
        public double? WeeklyUsed;
        public string RateTimestamp;
        public DateTimeOffset? RateTimeUtc;
        public DateTime FileLastWriteUtc;
    }

    public static string ReadCodexJson()
    {
        string home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (String.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        string sessionsRoot = Path.Combine(home, "sessions");
        var liveTask = Task.Run(() => CodexCli.ReadJson());
        string sessionJson = ReadSessions(sessionsRoot, DateTimeOffset.UtcNow);
        string liveJson = liveTask.Result;
        return MergeCodex(liveJson, sessionJson);
    }

    internal static string MergeCodex(string liveCliJson, string sessionJson)
    {
        var json = new JavaScriptSerializer();
        var live = json.DeserializeObject(liveCliJson ?? "") as JsonMap;
        var session = json.DeserializeObject(sessionJson ?? "") as JsonMap;
        var liveCodex = Child(live, "codex");
        var sessionCodex = Child(session, "codex");

        if (liveCodex != null)
        {
            var merged = sessionCodex != null ? new JsonMap(sessionCodex) : EmptyCodex();
            object live5h = Value(liveCodex, "five_hour_used");
            object liveWeekly = Value(liveCodex, "weekly_used");
            if (live5h != null) merged["five_hour_used"] = live5h;
            if (liveWeekly != null) merged["weekly_used"] = liveWeekly;

            string updated = Value(live, "updated_at") as string ?? Value(session, "updated_at") as string;
            string notice = sessionCodex != null
                ? "已通过 Codex 官方接口读取实时配额（5H / Weekly）。"
                : "已通过 Codex 官方接口读取实时配额（暂未找到本机会话上下文）。";
            return json.Serialize(new
            {
                type = "usage",
                source = "codex",
                retrieval = "codex_app_server",
                updated_at = updated,
                codex = merged,
                notice = notice
            });
        }

        if (sessionCodex != null)
        {
            session["retrieval"] = "session_logs";
            return json.Serialize(session);
        }

        string sessionErr = Value(session, "error") as string;
        string liveErr = Value(live, "error") as string;
        return Failure("codex", !String.IsNullOrEmpty(sessionErr) ? sessionErr : (liveErr ?? "无法读取 Codex 用量数据。"));
    }

    internal static string ReadSessions(string root, DateTimeOffset now)
    {
        try
        {
            var candidates = CollectCandidateFiles(root);
            var snapshots = new List<CodexSessionSnapshot>();
            foreach (var candidate in candidates)
            {
                try
                {
                    var snap = ParseSessionFile(candidate, now);
                    if (snap != null && snap.HasUsage) snapshots.Add(snap);
                }
                catch (IOException) { continue; }
            }

            if (snapshots.Count == 0)
                return Failure("codex", "最近 " + MaxCandidateFiles + " 个本机会话里没有可读取的用量记录。请先在 Codex 完成一次请求。");

            // Session state (model / context / tasks) comes from the most recently updated active session.
            CodexSessionSnapshot activeSession = snapshots[0];

            // Account rate limits (5H / Weekly) are shared globally across sessions: pick the newest valid event by timestamp.
            CodexSessionSnapshot latestRates = null;
            foreach (var snap in snapshots)
            {
                if (!snap.HasRates) continue;
                if (latestRates == null) { latestRates = snap; continue; }
                DateTimeOffset snapTime = snap.RateTimeUtc ?? new DateTimeOffset(snap.FileLastWriteUtc, TimeSpan.Zero);
                DateTimeOffset bestTime = latestRates.RateTimeUtc ?? new DateTimeOffset(latestRates.FileLastWriteUtc, TimeSpan.Zero);
                int cmp = snapTime.CompareTo(bestTime);
                if (cmp > 0 || (cmp == 0 && snap.IsPrimaryBucket && !latestRates.IsPrimaryBucket))
                    latestRates = snap;
                else if (!latestRates.IsPrimaryBucket && snap.IsPrimaryBucket && (bestTime - snapTime).TotalMinutes <= 5)
                    latestRates = snap;
            }

            var codex = EmptyCodex();
            codex["model"] = activeSession.Model;
            codex["context_used"] = activeSession.ContextUsed.HasValue ? (object)activeSession.ContextUsed.Value : null;
            if (activeSession.TasksTotal > 0)
            {
                codex["tasks_done"] = activeSession.TasksDone;
                codex["tasks_total"] = activeSession.TasksTotal;
                codex["task_note"] = activeSession.TaskRunning ? "Running..." : FormatDuration(activeSession.LastDurationMs);
            }

            if (latestRates != null)
            {
                codex["five_hour_used"] = latestRates.FiveHourUsed.HasValue ? (object)latestRates.FiveHourUsed.Value : null;
                codex["weekly_used"] = latestRates.WeeklyUsed.HasValue ? (object)latestRates.WeeklyUsed.Value : null;
            }

            string updatedAt = activeSession.SessionTimestamp;
            if (latestRates != null && !String.IsNullOrEmpty(latestRates.RateTimestamp))
            {
                DateTimeOffset sTime = activeSession.SessionTimeUtc ?? DateTimeOffset.MinValue;
                DateTimeOffset rTime = latestRates.RateTimeUtc ?? DateTimeOffset.MinValue;
                if (rTime >= sTime || String.IsNullOrEmpty(updatedAt)) updatedAt = latestRates.RateTimestamp;
            }

            return new JavaScriptSerializer().Serialize(new { type = "usage", source = "codex", updated_at = updatedAt, codex = codex });
        }
        catch (IOException) { return Failure("codex", "无法读取本机 Codex 日志。"); }
        catch (UnauthorizedAccessException) { return Failure("codex", "当前 Windows 用户没有读取 Codex 日志的权限。"); }
    }

    private static List<FileInfo> CollectCandidateFiles(string root)
    {
        var candidates = new List<FileInfo>();
        if (Directory.Exists(root))
        {
            foreach (string year in DateFolders(root, 4))
                foreach (string month in DateFolders(year, 2))
                    foreach (string day in DateFolders(month, 2))
                        AddRolloutsFromDir(new DirectoryInfo(day), candidates);
            AddRolloutsFromDir(new DirectoryInfo(root), candidates);
        }

        string parent = Path.GetDirectoryName(root);
        if (!String.IsNullOrEmpty(parent))
        {
            string archived = Path.Combine(parent, "archived_sessions");
            if (Directory.Exists(archived)) AddRolloutsFromDir(new DirectoryInfo(archived), candidates);
        }

        candidates.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        if (candidates.Count > MaxCandidateFiles)
            candidates.RemoveRange(MaxCandidateFiles, candidates.Count - MaxCandidateFiles);
        return candidates;
    }

    private static void AddRolloutsFromDir(DirectoryInfo dir, List<FileInfo> candidates)
    {
        try
        {
            foreach (var file in dir.EnumerateFiles("rollout-*.jsonl"))
                if ((file.Attributes & FileAttributes.ReparsePoint) == 0)
                    candidates.Add(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static CodexSessionSnapshot ParseSessionFile(FileInfo file, DateTimeOffset now)
    {
        var snap = new CodexSessionSnapshot { FileLastWriteUtc = file.LastWriteTimeUtc };
        var json = new JavaScriptSerializer { MaxJsonLength = MaxSessionBytes };
        double nowSec = (now.UtcDateTime - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

        using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long length = stream.Length;
            if (length == 0) return null;

            // Scan backward in 2 MB windows (up to 8 MB) until we find usage data.
            long windowEnd = length;
            for (int chunkIdx = 0; chunkIdx < 4 && windowEnd > 0; chunkIdx++)
            {
                long windowStart = Math.Max(0, windowEnd - MaxSessionBytes);
                int chunkLen = (int)(windowEnd - windowStart);
                stream.Position = windowStart;
                byte[] buf = new byte[chunkLen];
                int count = ReadFully(stream, buf);
                var chunkSnap = ParseSessionChunk(Encoding.UTF8.GetString(buf, 0, count), windowStart > 0, json, nowSec);

                if (chunkSnap.Model != null && snap.Model == null) snap.Model = chunkSnap.Model;
                if (chunkSnap.ContextUsed.HasValue && !snap.ContextUsed.HasValue) snap.ContextUsed = chunkSnap.ContextUsed;
                if (chunkSnap.TasksTotal > 0 && snap.TasksTotal == 0)
                {
                    snap.TasksTotal = chunkSnap.TasksTotal;
                    snap.TasksDone = chunkSnap.TasksDone;
                    snap.TaskRunning = chunkSnap.TaskRunning;
                    snap.LastDurationMs = chunkSnap.LastDurationMs;
                }
                if (chunkSnap.HasRates && !snap.HasRates)
                {
                    snap.HasRates = true;
                    snap.IsPrimaryBucket = chunkSnap.IsPrimaryBucket;
                    snap.FiveHourUsed = chunkSnap.FiveHourUsed;
                    snap.WeeklyUsed = chunkSnap.WeeklyUsed;
                    snap.RateTimestamp = chunkSnap.RateTimestamp;
                    snap.RateTimeUtc = chunkSnap.RateTimeUtc;
                }
                if (chunkSnap.HasUsage)
                {
                    snap.HasUsage = true;
                    if (String.IsNullOrEmpty(snap.SessionTimestamp))
                    {
                        snap.SessionTimestamp = chunkSnap.SessionTimestamp;
                        snap.SessionTimeUtc = chunkSnap.SessionTimeUtc;
                    }
                    break;
                }
                windowEnd = windowStart;
            }

            if (snap.HasUsage && snap.Model == null && length > MaxSessionBytes)
            {
                stream.Position = 0;
                byte[] head = new byte[(int)Math.Min(length, 64 * 1024)];
                int headCount = ReadFully(stream, head);
                using (var lines = new StringReader(Encoding.UTF8.GetString(head, 0, headCount)))
                {
                    string line;
                    while ((line = lines.ReadLine()) != null)
                    {
                        if (line.Length > MaxSessionBytes || !line.Contains("\"turn_context\"")) continue;
                        try
                        {
                            var evt = json.DeserializeObject(line) as JsonMap;
                            if ((Value(evt, "type") as string) != "turn_context") continue;
                            var payload = Child(evt, "payload");
                            string model = ShortText(Value(payload, "model"), 80);
                            string effort = ShortText(Value(payload, "effort"), 24);
                            if (model != null) snap.Model = effort != null ? (model + " · " + effort) : model;
                        }
                        catch (ArgumentException) { continue; }
                        catch (InvalidOperationException) { continue; }
                    }
                }
            }
        }
        return snap.HasUsage ? snap : null;
    }

    private static CodexSessionSnapshot ParseSessionChunk(string text, bool skipFirstPartialLine, JavaScriptSerializer json, double nowSec)
    {
        var snap = new CodexSessionSnapshot();
        using (var lines = new StringReader(text))
        {
            if (skipFirstPartialLine) lines.ReadLine();
            string line;
            while ((line = lines.ReadLine()) != null)
            {
                if (line.Length == 0 || line.Length > MaxSessionBytes) continue;
                // Check full line for known event tokens without truncating long headers/payloads.
                if (!line.Contains("\"turn_context\"") && !line.Contains("\"token_count\"") &&
                    !line.Contains("\"task_started\"") && !line.Contains("\"task_complete\""))
                    continue;

                JsonMap evt;
                try { evt = json.DeserializeObject(line) as JsonMap; }
                catch (ArgumentException) { continue; }
                catch (InvalidOperationException) { continue; }
                if (evt == null) continue;

                var payload = Child(evt, "payload");
                string type = Value(evt, "type") as string;
                if (type == "turn_context")
                {
                    string model = ShortText(Value(payload, "model"), 80);
                    string effort = ShortText(Value(payload, "effort"), 24);
                    if (model != null)
                        snap.Model = effort != null ? (model + " · " + effort) : model;
                    continue;
                }
                if (type != "event_msg") continue;
                string ptype = Value(payload, "type") as string;
                if (ptype == "task_started")
                {
                    snap.TasksTotal++;
                    snap.TaskRunning = true;
                    continue;
                }
                if (ptype == "task_complete")
                {
                    snap.TasksDone++;
                    snap.TaskRunning = false;
                    double? dur = Number(Value(payload, "duration_ms"));
                    if (dur.HasValue) snap.LastDurationMs = dur.Value;
                    continue;
                }
                if (ptype != "token_count") continue;

                var info = Child(payload, "info");
                var rates = Child(payload, "rate_limits");
                if (info == null && rates == null) continue;

                string evtTs = ShortText(Value(evt, "timestamp"), 64);
                DateTimeOffset? parsedTs = ParseTimestamp(evtTs);

                if (info != null)
                {
                    double? used = Number(Value(Child(info, "last_token_usage"), "total_tokens"));
                    double? capacity = Number(Value(info, "model_context_window"));
                    if (used >= 0 && capacity > 0)
                        snap.ContextUsed = Math.Min(100, Math.Round(100 * used.Value / capacity.Value, 1));
                }

                if (rates != null)
                {
                    string id = Value(rates, "limit_id") as string;
                    bool isPrimaryBucket = String.IsNullOrEmpty(id) || String.Equals(id, "codex", StringComparison.OrdinalIgnoreCase);
                    if (isPrimaryBucket || !snap.IsPrimaryBucket)
                    {
                        double? fiveH = null, weekly = null;
                        ExtractSessionRateWindows(rates, nowSec, out fiveH, out weekly);
                        if (fiveH.HasValue || weekly.HasValue)
                        {
                            if (isPrimaryBucket && !snap.IsPrimaryBucket)
                            {
                                snap.FiveHourUsed = null;
                                snap.WeeklyUsed = null;
                            }
                            if (fiveH.HasValue) snap.FiveHourUsed = fiveH.Value;
                            if (weekly.HasValue) snap.WeeklyUsed = weekly.Value;
                            snap.HasRates = true;
                            snap.IsPrimaryBucket = isPrimaryBucket;
                            if (evtTs != null) snap.RateTimestamp = evtTs;
                            if (parsedTs.HasValue) snap.RateTimeUtc = parsedTs;
                        }
                    }
                }

                snap.HasUsage = true;
                if (evtTs != null) snap.SessionTimestamp = evtTs;
                if (parsedTs.HasValue) snap.SessionTimeUtc = parsedTs;
            }
        }
        return snap;
    }

    private static void ExtractSessionRateWindows(JsonMap rates, double nowSec, out double? fiveHour, out double? weekly)
    {
        fiveHour = null;
        weekly = null;
        var primary = Child(rates, "primary");
        var secondary = Child(rates, "secondary");

        foreach (var w in new[] { primary, secondary })
        {
            if (w == null) continue;
            double? minutes = Number(Value(w, "window_minutes")) ?? Number(Value(w, "windowDurationMins"));
            double? pct = Number(Percent(Value(w, "used_percent") ?? Value(w, "usedPercent")));
            if (!pct.HasValue) continue;
            double? reset = Number(Value(w, "resets_at")) ?? Number(Value(w, "resetsAt"));
            if (reset.HasValue && reset.Value > 100000000000.0) reset = reset.Value / 1000.0;
            bool expired = reset.HasValue && reset.Value <= nowSec;
            double val = expired ? 0.0 : pct.Value;

            if (minutes == 300) fiveHour = val;
            else if (minutes == 10080) weekly = val;
        }

        if (!fiveHour.HasValue && !weekly.HasValue && primary != null && secondary != null)
        {
            double? pMins = Number(Value(primary, "window_minutes")) ?? Number(Value(primary, "windowDurationMins"));
            double? sMins = Number(Value(secondary, "window_minutes")) ?? Number(Value(secondary, "windowDurationMins"));
            double? pPct = Number(Percent(Value(primary, "used_percent") ?? Value(primary, "usedPercent")));
            double? sPct = Number(Percent(Value(secondary, "used_percent") ?? Value(secondary, "usedPercent")));
            if (pPct.HasValue && sPct.HasValue && pMins.HasValue && sMins.HasValue && pMins.Value != sMins.Value)
            {
                double? pReset = Number(Value(primary, "resets_at")) ?? Number(Value(primary, "resetsAt"));
                double? sReset = Number(Value(secondary, "resets_at")) ?? Number(Value(secondary, "resetsAt"));
                if (pReset.HasValue && pReset.Value > 100000000000.0) pReset = pReset.Value / 1000.0;
                if (sReset.HasValue && sReset.Value > 100000000000.0) sReset = sReset.Value / 1000.0;
                double pVal = (pReset.HasValue && pReset.Value <= nowSec) ? 0.0 : pPct.Value;
                double sVal = (sReset.HasValue && sReset.Value <= nowSec) ? 0.0 : sPct.Value;
                if (pMins.Value < sMins.Value) { fiveHour = pVal; weekly = sVal; }
                else { weekly = pVal; fiveHour = sVal; }
            }
        }
    }

    private static DateTimeOffset? ParseTimestamp(string raw)
    {
        if (String.IsNullOrEmpty(raw)) return null;
        DateTimeOffset dt;
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
            return dt;
        return null;
    }

    private static string CursorSelectionPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "EInkMonitorManager", "cursor-usage-path.txt");
    }

    public static string SetCursorFile(string path)
    {
        return SetCursorFile(path, CursorSelectionPath());
    }

    internal static string SetCursorFile(string path, string target)
    {
        try
        {
            path = Path.GetFullPath(path);
            string snapshot = ReadCursorFile(path);
            var parsed = new JavaScriptSerializer().DeserializeObject(snapshot) as JsonMap;
            if (Child(parsed, "cursor") == null) return snapshot;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temp = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, path);
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            parsed["selected"] = true;
            return new JavaScriptSerializer().Serialize(parsed);
        }
        catch (IOException e) { return Failure("cursor", e.Message); }
        catch (UnauthorizedAccessException) { return Failure("cursor", "Access denied saving Cursor usage file path."); }
        catch (ArgumentException) { return Failure("cursor", "Invalid Cursor usage file path."); }
    }

    private static string AntigravitySelectionPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "EInkMonitorManager", "antigravity-usage-path.txt");
    }

    public static string SetAntigravityFile(string path)
    {
        return SetAntigravityFile(path, AntigravitySelectionPath());
    }

    internal static string SetAntigravityFile(string path, string target)
    {
        try
        {
            path = Path.GetFullPath(path);
            string snapshot = ReadAntigravityFile(path);
            var parsed = new JavaScriptSerializer().DeserializeObject(snapshot) as JsonMap;
            if (Child(parsed, "antigravity") == null) return snapshot;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temp = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, path);
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            parsed["selected"] = true;
            return new JavaScriptSerializer().Serialize(parsed);
        }
        catch (IOException e) { return Failure("antigravity", e.Message); }
        catch (UnauthorizedAccessException) { return Failure("antigravity", "Access denied saving Antigravity usage file path."); }
        catch (ArgumentException) { return Failure("antigravity", "Invalid Antigravity usage file path."); }
    }

    public static string ReadAntigravityJson()
    {
        return ReadAntigravityWithFallback(AntigravitySelectionPath(), ReadAntigravityLive);
    }

    private static string ReadAntigravityLive()
    {
        var json = new JavaScriptSerializer();
        string cli = AntigravityCli.ReadJson();
        var cliResult = json.DeserializeObject(cli) as JsonMap;
        if (Child(cliResult, "antigravity") != null) return cli;
        string fallback = ReadAntigravityCloudOrLocal();
        var result = json.DeserializeObject(fallback) as JsonMap;
        if (Child(result, "antigravity") != null)
        {
            result["notice"] = "官方 CLI 不可用，使用其他采集来源。" + (Value(result, "notice") as string ?? "");
            return json.Serialize(result);
        }
        return Failure("antigravity", (Value(cliResult, "error") as string ?? "官方 CLI 不可用。") + " " + Value(result, "error"));
    }

    private static string ReadAntigravityCloudOrLocal()
    {
        if (!AntigravityCloud.HasCredentials) return AntigravityProvider.ReadJson();
        string cloud = AntigravityCloud.ReadJson();
        var json = new JavaScriptSerializer();
        var cloudResult = json.DeserializeObject(cloud) as JsonMap;
        if (Child(cloudResult, "antigravity") != null) return cloud;
        string local = AntigravityProvider.ReadJson();
        var localResult = json.DeserializeObject(local) as JsonMap;
        if (Child(localResult, "antigravity") != null)
        {
            localResult["notice"] = "云端查询失败，使用本机服务。" + Value(cloudResult, "error");
            return json.Serialize(localResult);
        }
        return Failure("antigravity", (Value(cloudResult, "error") as string ?? "云端查询失败。") +
            " 本机服务：" + (Value(localResult, "error") as string ?? "不可用。"));
    }

    internal static string ReadAntigravityWithFallback(string path, Func<string> readLive)
    {
        var json = new JavaScriptSerializer();
        string live = readLive();
        var response = json.DeserializeObject(live) as JsonMap;
        if (Child(response, "antigravity") != null) return live;
        string file = ReadAntigravityJson(path);
        var fallback = json.DeserializeObject(file) as JsonMap;
        if (Child(fallback, "antigravity") != null)
        {
            fallback["retrieval"] = "file_fallback";
            fallback["notice"] = "自动采集不可用，当前使用备用 JSON。" + (Value(response, "error") as string ?? "");
            return json.Serialize(fallback);
        }
        return Failure("antigravity", (Value(response, "error") as string ?? "无法获取本机 Antigravity 额度。") +
            " 备用 JSON 也不可用：" + (Value(fallback, "error") as string ?? "格式无效。"));
    }

    internal static string ReadAntigravityJson(string path)
    {
        try
        {
            if (File.Exists(path)) return ReadAntigravityFile(File.ReadAllText(path));
        }
        catch (IOException) { return Failure("antigravity", "Cannot read the saved Antigravity file selection."); }
        catch (UnauthorizedAccessException) { return Failure("antigravity", "Access denied reading Antigravity file selection."); }
        path = Environment.GetEnvironmentVariable("EINK_ANTIGRAVITY_USAGE_FILE");
        if (String.IsNullOrWhiteSpace(path))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Antigravity", "usage.json");
        return ReadAntigravityFile(path);
    }

    private static string ReadAntigravityFile(string path)
    {
        if (!File.Exists(path))
            return Failure("antigravity", "未找到 Antigravity 用量文件。请点击「选择并跟随用量文件」选择 JSON，或更新默认路径：" + path);
        var json = new JavaScriptSerializer();
        var input = json.DeserializeObject(ReadFileJson(path)) as JsonMap;
        var antigravity = Child(input, "antigravity");
        if (antigravity == null)
            return Failure("antigravity", Value(input, "error") as string ?? "文件中需要提供 antigravity 额度数据或 agusage JSON。");
        return json.Serialize(new { type = "usage", source = "antigravity", antigravity = antigravity,
            updated_at = Value(input, "updated_at") ?? File.GetLastWriteTimeUtc(path).ToString("o") });
    }

    public static string ReadCursorJson()
    {
        return ReadCursorJson(CursorSelectionPath());
    }

    internal static string ReadCursorJson(string path)
    {
        try
        {
            if (File.Exists(path)) return ReadCursorFile(File.ReadAllText(path));
        }
        catch (IOException) { return Failure("cursor", "Cannot read the saved Cursor file selection."); }
        catch (UnauthorizedAccessException) { return Failure("cursor", "Access denied reading Cursor file selection."); }
        path = Environment.GetEnvironmentVariable("EINK_CURSOR_USAGE_FILE");
        if (String.IsNullOrWhiteSpace(path))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Cursor", "User", "usage.json");
        return ReadCursorFile(path);
    }

    private static string ReadCursorFile(string path)
    {
        if (!File.Exists(path))
            return Failure("cursor", "未找到 Cursor 用量文件。请点击「选择并跟随用量文件」选择 JSON，或更新默认路径：" + path);
        var json = new JavaScriptSerializer();
        var input = json.DeserializeObject(ReadFileJson(path)) as JsonMap;
        var cursor = Child(input, "cursor");
        if (cursor == null)
            return Failure("cursor", Value(input, "error") as string ?? "文件中需要提供 cursor.usage 百分比。");
        return json.Serialize(new { type = "usage", source = "cursor", cursor = cursor,
            updated_at = Value(input, "updated_at") ?? File.GetLastWriteTimeUtc(path).ToString("o") });
    }

    public static string ReadFileJson(string path)
    {
        try
        {
            var json = new JavaScriptSerializer { MaxJsonLength = MaxJsonFileBytes, RecursionLimit = 16 };
            JsonMap input;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaxJsonFileBytes)
                    return Failure("file", "用量 JSON 文件不能超过 64 KB。");
                byte[] bytes = new byte[stream.Length];
                int count = ReadFully(stream, bytes);
                string raw = new UTF8Encoding(false, true).GetString(bytes, 0, count).TrimStart('\uFEFF');
                input = json.DeserializeObject(raw) as JsonMap;
            }
            var result = new JsonMap { { "type", "usage" }, { "source", "file" } };
            if (input != null && !input.ContainsKey("antigravity") && Value(input, "models") is object[])
            {
                var parsedModels = ParseAgusageModels(Value(input, "models") as object[]);
                if (parsedModels != null) result["antigravity"] = parsedModels;
            }
            foreach (string group in new[] { "codex", "antigravity", "cursor" })
            {
                if (input == null || !input.ContainsKey(group)) continue;
                var source = Child(input, group);
                if (source == null) return Failure("file", group + " 必须是一个 JSON 对象。");
                var values = group == "codex" ? EmptyCodex()
                    : group == "antigravity" ? EmptyAntigravity()
                    : new JsonMap { { "usage", null } };
                bool known = false;
                foreach (string key in new List<string>(values.Keys))
                {
                    if (!source.ContainsKey(key)) continue;
                    known = true;
                    object value = source[key];
                    if (value == null) continue;
                    bool isText = key == "model" || key.EndsWith("_reset", StringComparison.Ordinal);
                    values[key] = isText ? ShortText(value, key == "model" ? 100 : 24) : Percent(value);
                    if (values[key] == null)
                        return Failure("file", key + (isText ? " 必须是有效文本。" : " 必须是 0–100 的数字。"));
                }
                if (!known) return Failure("file", group + " 中没有支持的用量字段。");
                result[group] = values;
            }
            if (!result.ContainsKey("codex") && !result.ContainsKey("antigravity") && !result.ContainsKey("cursor"))
                return Failure("file", "需要 codex 或 antigravity 对象，例如 {\"antigravity\":{\"gemini_5h\":96,\"gemini_weekly\":98}}。");
            result["updated_at"] = ShortText(Value(input, "updated_at") ?? Value(input, "timestamp"), 64);
            return json.Serialize(result);
        }
        catch (IOException) { return Failure("file", "无法读取选中的 JSON 文件。"); }
        catch (UnauthorizedAccessException) { return Failure("file", "没有权限读取所选文件。"); }
        catch (ArgumentException) { return Failure("file", "请选择 UTF-8 编码的有效 JSON 文件。"); }
        catch (InvalidOperationException) { return Failure("file", "JSON 格式无效或嵌套过深。"); }
    }

    private static IEnumerable<string> DateFolders(string parent, int digits)
    {
        foreach (var folder in new DirectoryInfo(parent).EnumerateDirectories())
        {
            int value;
            if (folder.Name.Length == digits &&
                Int32.TryParse(folder.Name, NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
                (folder.Attributes & FileAttributes.ReparsePoint) == 0)
                yield return folder.FullName;
        }
    }

    private static int ReadFully(Stream stream, byte[] bytes)
    {
        int count = 0, read;
        while (count < bytes.Length && (read = stream.Read(bytes, count, bytes.Length - count)) != 0)
            count += read;
        return count;
    }

    private static string FormatDuration(double? durationMs)
    {
        if (!durationMs.HasValue || durationMs.Value < 0) return "Done";
        int totalSec = (int)Math.Round(durationMs.Value / 1000.0);
        if (totalSec < 60) return "Done (" + totalSec + "s)";
        int min = totalSec / 60, sec = totalSec % 60;
        return "Done (" + min + "m " + sec + "s)";
    }

    private static JsonMap EmptyCodex()
    {
        return new JsonMap { { "model", null }, { "context_used", null },
            { "five_hour_used", null }, { "weekly_used", null } };
    }

    private static JsonMap EmptyAntigravity()
    {
        return new JsonMap {
            { "gemini_5h", null }, { "gemini_weekly", null },
            { "gemini_5h_reset", null }, { "gemini_weekly_reset", null },
            { "claude_5h", null }, { "claude_weekly", null },
            { "claude_5h_reset", null }, { "claude_weekly_reset", null }
        };
    }

    private static JsonMap ParseAgusageModels(object[] models)
    {
        if (models == null || models.Length == 0) return null;
        var ag = EmptyAntigravity();
        bool found = false;
        foreach (var item in models)
        {
            var m = item as JsonMap;
            var quota = Child(m, "quota");
            if (m == null || quota == null) continue;
            string id = ((Value(m, "model_id") as string) ?? (Value(m, "display_name") as string) ?? "").ToLowerInvariant();
            double? frac = Number(Value(quota, "remaining_fraction"));
            if (!frac.HasValue || frac.Value < 0 || frac.Value > 1) continue;
            double pct = Math.Round(frac.Value * 100, 1);
            string reset = ShortText(Value(quota, "reset_delay"), 24);
            bool isGemini = id.Contains("gemini");
            bool isClaudeOrGpt = id.Contains("claude") || id.Contains("gpt");
            if (!isGemini && !isClaudeOrGpt) continue;
            found = true;
            string prefix = isGemini ? "gemini_" : "claude_";
            if (ag[prefix + "5h"] == null || Convert.ToDouble(ag[prefix + "5h"], CultureInfo.InvariantCulture) > pct)
            {
                ag[prefix + "5h"] = pct;
                ag[prefix + "5h_reset"] = reset;
            }
        }
        return found ? ag : null;
    }

    private static object Value(JsonMap map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) ? value : null;
    }
    private static JsonMap Child(JsonMap map, string key) { return Value(map, key) as JsonMap; }
    private static string ShortText(object value, int max)
    {
        string text = value as string;
        return !String.IsNullOrWhiteSpace(text) && text.Length <= max ? text.Trim() : null;
    }
    private static double? Number(object value)
    {
        if (!(value is int || value is long || value is decimal || value is double)) return null;
        double n = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        return Double.IsInfinity(n) || Double.IsNaN(n) ? null : (double?)n;
    }
    private static object Percent(object value)
    {
        double? n = Number(value);
        return n >= 0 && n <= 100 ? (object)n.Value : null;
    }
    private static string Failure(string source, string message)
    {
        return new JavaScriptSerializer().Serialize(new { type = "usage", source = source, error = message });
    }
}
