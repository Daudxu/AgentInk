using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class CodexCli
{
    const int MaxChars = 1024 * 1024;
    static readonly object Gate = new object();

    static JavaScriptSerializer Json()
    {
        return new JavaScriptSerializer { MaxJsonLength = MaxChars, RecursionLimit = 32 };
    }

    static object Value(Map map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) ? value : null;
    }

    static Map Child(Map map, string key)
    {
        return Value(map, key) as Map;
    }

    public static string ReadJson()
    {
        lock (Gate)
        {
            try
            {
                string exe = FindExecutable();
                if (exe == null) return Failure("未检测到 Codex CLI，将使用本地会话日志读取。");

                bool isCmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
                string fileName = isCmd ? "cmd.exe" : exe;
                string arguments = isCmd
                    ? "/c \"" + exe + "\" app-server --stdio"
                    : "app-server --stdio";

                var start = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = Path.GetTempPath()
                };

                using (var process = new Process { StartInfo = start })
                {
                    process.Start();
                    var stderrDrain = Task.Run(() => DrainStderr(process.StandardError));
                    try
                    {
                        var stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
                        stdin.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"AgentInk\",\"version\":\"1.1.0\"}}}");
                        stdin.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}");
                        stdin.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":null}");

                        string rateLine = ReadRateLimitsLine(process.StandardOutput, 12000);
                        try { stdin.Close(); } catch (IOException) { } catch (ObjectDisposedException) { }
                        if (!process.WaitForExit(1000))
                        {
                            try { process.Kill(); } catch (InvalidOperationException) { }
                            process.WaitForExit(1000);
                        }
                        if (rateLine == null)
                            return Failure("Codex app-server 实时配额查询超时。");
                        return ParseJson(rateLine, DateTimeOffset.UtcNow);
                    }
                    finally
                    {
                        if (!process.HasExited)
                        {
                            try { process.Kill(); } catch (InvalidOperationException) { }
                        }
                        try { stderrDrain.Wait(300); } catch (AggregateException) { }
                    }
                }
            }
            catch (Exception e)
            {
                if (e is OutOfMemoryException) throw;
                return Failure("无法通过 Codex CLI 查询实时配额：" + e.Message);
            }
        }
    }

    static string ReadRateLimitsLine(StreamReader reader, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var json = Json();
        while (DateTime.UtcNow < deadline)
        {
            int remaining = (int)Math.Max(50, (deadline - DateTime.UtcNow).TotalMilliseconds);
            var lineTask = reader.ReadLineAsync();
            if (!lineTask.Wait(remaining)) return null;
            string line = lineTask.Result;
            if (line == null) return null;
            if (line.Length == 0 || line.Length > MaxChars) continue;
            if (!line.Contains("\"id\"") || !line.Contains("2")) continue;
            try
            {
                var obj = json.DeserializeObject(line) as Map;
                object idObj = Value(obj, "id");
                if (idObj != null && Convert.ToInt64(idObj, CultureInfo.InvariantCulture) == 2)
                    return line;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (FormatException) { }
        }
        return null;
    }

    static void DrainStderr(StreamReader reader)
    {
        try
        {
            char[] buf = new char[1024];
            while (reader.Read(buf, 0, buf.Length) > 0) { }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    internal static string FindExecutable()
    {
        var dirs = new List<string>();
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string raw in pathEnv.Split(Path.PathSeparator))
        {
            string dir = (raw ?? "").Trim().Trim('"');
            if (String.IsNullOrEmpty(dir)) continue;
            try
            {
                if (!Path.IsPathRooted(dir)) continue;
                dirs.Add(dir);
                string exe = Path.Combine(dir, "codex.exe");
                if (File.Exists(exe)) return exe;
            }
            catch (ArgumentException) { }
        }

        string appDataNpm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        if (Directory.Exists(appDataNpm)) dirs.Add(appDataNpm);

        foreach (string dir in dirs)
        {
            string nativeExe = FindNativeUnderNpmDir(dir);
            if (nativeExe != null) return nativeExe;
        }

        string vscodeExt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vscode", "extensions");
        if (Directory.Exists(vscodeExt))
        {
            try
            {
                string best = null;
                foreach (string folder in Directory.GetDirectories(vscodeExt, "openai.chatgpt-*"))
                {
                    string candidate = Path.Combine(folder, "bin", "windows-x86_64", "codex.exe");
                    if (File.Exists(candidate)) best = candidate;
                }
                if (best != null) return best;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        foreach (string dir in dirs)
        {
            try
            {
                string cmd = Path.Combine(dir, "codex.cmd");
                if (File.Exists(cmd)) return cmd;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    static string FindNativeUnderNpmDir(string dir)
    {
        string[] relativePaths = new[]
        {
            Path.Combine("node_modules", "@openai", "codex", "node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe"),
            Path.Combine("node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe"),
            Path.Combine("node_modules", "@openai", "codex", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe")
        };
        foreach (string rel in relativePaths)
        {
            try
            {
                string full = Path.Combine(dir, rel);
                if (File.Exists(full)) return full;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    internal static string ParseJson(string raw, DateTimeOffset now)
    {
        try
        {
            var json = Json();
            var root = json.DeserializeObject(raw ?? "") as Map;
            if (root == null) return Failure("Codex app-server 返回内容无效。");

            var rpcError = Child(root, "error");
            if (rpcError != null)
            {
                string msg = Value(rpcError, "message") as string ?? "Codex 账号未登录或无法读取配额。";
                return Failure(msg);
            }

            Map result = Child(root, "result") ?? root;
            Map bucket = SelectCodexBucket(result);
            if (bucket == null) return Failure("Codex 实时接口未返回可用配额快照。");

            double? fiveHour = null;
            double? weekly = null;
            double nowSec = (now.UtcDateTime - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

            var primary = Child(bucket, "primary");
            var secondary = Child(bucket, "secondary");
            var candidates = new List<KeyValuePair<string, Map>>();
            if (primary != null) candidates.Add(new KeyValuePair<string, Map>("primary", primary));
            if (secondary != null) candidates.Add(new KeyValuePair<string, Map>("secondary", secondary));

            foreach (var entry in candidates)
            {
                var w = entry.Value;
                double? mins = Number(Value(w, "windowDurationMins")) ?? Number(Value(w, "window_minutes"));
                double? pct = Percent(Value(w, "usedPercent")) ?? Percent(Value(w, "used_percent"));
                if (!pct.HasValue) continue;
                double? reset = NormalizeEpochSeconds(Number(Value(w, "resetsAt")) ?? Number(Value(w, "resets_at")));
                double effective = (reset.HasValue && reset.Value <= nowSec) ? 0.0 : pct.Value;

                if (mins == 300) fiveHour = effective;
                else if (mins == 10080) weekly = effective;
            }

            // Fallback mapping if windowDurationMins is omitted or non-standard on a plan.
            if (!fiveHour.HasValue && !weekly.HasValue && primary != null)
            {
                double? pPct = Percent(Value(primary, "usedPercent")) ?? Percent(Value(primary, "used_percent"));
                double? pMins = Number(Value(primary, "windowDurationMins")) ?? Number(Value(primary, "window_minutes"));
                double? sPct = secondary != null ? (Percent(Value(secondary, "usedPercent")) ?? Percent(Value(secondary, "used_percent"))) : null;
                double? sMins = secondary != null ? (Number(Value(secondary, "windowDurationMins")) ?? Number(Value(secondary, "window_minutes"))) : null;

                if (pPct.HasValue && sPct.HasValue && pMins.HasValue && sMins.HasValue && pMins.Value != sMins.Value)
                {
                    if (pMins.Value < sMins.Value) { fiveHour = EffectivePct(primary, pPct.Value, nowSec); weekly = EffectivePct(secondary, sPct.Value, nowSec); }
                    else { weekly = EffectivePct(primary, pPct.Value, nowSec); fiveHour = EffectivePct(secondary, sPct.Value, nowSec); }
                }
                else if (pPct.HasValue && (!pMins.HasValue || pMins.Value <= 1440))
                {
                    fiveHour = EffectivePct(primary, pPct.Value, nowSec);
                    if (sPct.HasValue) weekly = EffectivePct(secondary, sPct.Value, nowSec);
                }
            }

            if (!fiveHour.HasValue && !weekly.HasValue)
                return Failure("Codex 实时接口返回中缺少 5H / Weekly 用量百分比。");

            var codex = new Map
            {
                { "five_hour_used", fiveHour.HasValue ? (object)Math.Round(fiveHour.Value, 1) : null },
                { "weekly_used", weekly.HasValue ? (object)Math.Round(weekly.Value, 1) : null }
            };
            return json.Serialize(new
            {
                type = "usage",
                source = "codex",
                retrieval = "codex_app_server",
                updated_at = now.ToString("o"),
                codex = codex,
                notice = "已通过 Codex 官方接口读取实时配额（5H / Weekly）。"
            });
        }
        catch (ArgumentException) { return Failure("Codex app-server 返回的 JSON 格式无效。"); }
        catch (InvalidOperationException) { return Failure("Codex app-server 返回的数据结构不受支持。"); }
    }

    static double EffectivePct(Map window, double pct, double nowSec)
    {
        double? reset = NormalizeEpochSeconds(Number(Value(window, "resetsAt")) ?? Number(Value(window, "resets_at")));
        return (reset.HasValue && reset.Value <= nowSec) ? 0.0 : pct;
    }

    static Map SelectCodexBucket(Map result)
    {
        var byId = Child(result, "rateLimitsByLimitId");
        var direct = Child(result, "rateLimits");
        if (byId != null)
        {
            var codexBucket = Child(byId, "codex");
            if (codexBucket != null) return codexBucket;
            foreach (var entry in byId)
            {
                var candidate = entry.Value as Map;
                if (candidate == null) continue;
                string lid = Value(candidate, "limitId") as string;
                if (String.Equals(lid, "codex", StringComparison.OrdinalIgnoreCase)) return candidate;
            }
        }
        if (direct != null)
        {
            string lid = Value(direct, "limitId") as string;
            if (String.IsNullOrEmpty(lid) || String.Equals(lid, "codex", StringComparison.OrdinalIgnoreCase))
                return direct;
        }
        if (byId != null)
        {
            foreach (var entry in byId)
            {
                var candidate = entry.Value as Map;
                if (candidate != null) return candidate;
            }
        }
        return direct;
    }

    static double? NormalizeEpochSeconds(double? raw)
    {
        if (!raw.HasValue) return null;
        return raw.Value > 100000000000.0 ? raw.Value / 1000.0 : raw.Value;
    }

    static double? Number(object value)
    {
        if (!(value is int || value is long || value is decimal || value is double)) return null;
        double n = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        return Double.IsInfinity(n) || Double.IsNaN(n) ? null : (double?)n;
    }

    static double? Percent(object value)
    {
        double? n = Number(value);
        return n >= 0 && n <= 100 ? n : null;
    }

    static string Failure(string message)
    {
        return Json().Serialize(new { type = "usage", source = "codex", error = message });
    }
}
