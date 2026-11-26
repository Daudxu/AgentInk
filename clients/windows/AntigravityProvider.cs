using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

// Only queries the running IDE's loopback service. Never persists its CSRF token.
internal static class AntigravityProvider
{
    const int MaxResponseBytes = 1024 * 1024;
    const string ServicePath = "/exa.language_server_pb.LanguageServerService/";
    internal sealed class Server
    {
        internal int Pid;
        internal string Token;
        internal bool UsesStdinAuthentication;
    }

    public static string ReadJson()
    {
        try
        {
            var servers = DiscoverServers();
            if (servers.Count == 0)
                return Failure("未发现已启动的 Antigravity 语言服务。请打开 Antigravity、登录账号并打开一个项目后重试。");
            bool readableToken = false, stdinAuthentication = false;
            foreach (var server in servers)
            {
                readableToken |= !String.IsNullOrEmpty(server.Token);
                stdinAuthentication |= server.UsesStdinAuthentication;
            }
            if (!readableToken) return Failure(AuthenticationError(stdinAuthentication));
            var ports = ListeningPorts();
            var budget = Stopwatch.StartNew();
            bool foundPort = false;
            foreach (var server in servers)
            {
                if (String.IsNullOrEmpty(server.Token)) continue;
                List<int> candidates;
                if (!ports.TryGetValue(server.Pid, out candidates)) continue;
                foreach (int port in candidates)
                {
                    foundPort = true;
                    foreach (string scheme in new[] { "http", "https" })
                        foreach (string method in new[] { "GetUserStatus", "GetCommandModelConfigs" })
                        {
                            int remaining = 12000 - (int)budget.ElapsedMilliseconds;
                            if (remaining <= 0) return Failure("Antigravity 额度读取超时，请稍后重试。");
                            try
                            {
                                string payload = Request(port, scheme, method, server.Token, Math.Min(1500, remaining));
                                string parsed = ParseQuota(payload, DateTimeOffset.UtcNow);
                                if (!new JavaScriptSerializer().Deserialize<Map>(parsed).ContainsKey("error")) return parsed;
                            }
                            catch (WebException e) { if (e.Response != null) e.Response.Close(); }
                            catch (IOException) { }
                        }
                }
            }
            return Failure(foundPort
                ? "Antigravity 本机接口未返回有效额度。请确认已登录；当前版本可能尚不支持此额度接口。"
                : "Antigravity 语言服务尚未监听本机端口，请等待项目加载完成后重试。");
        }
        catch (ManagementException) { return Failure("无法发现 Antigravity 进程，请确认 Windows WMI 服务可用。"); }
        catch (UnauthorizedAccessException) { return Failure("没有权限读取 Antigravity 进程信息，请使用同一 Windows 用户运行两个程序。"); }
        catch (System.Runtime.InteropServices.COMException) { return Failure("Windows 进程查询不可用，无法自动发现 Antigravity。"); }
        catch (System.Security.SecurityException) { return Failure("当前环境不允许读取 Antigravity 进程信息。"); }
        catch (InvalidOperationException) { return Failure("无法读取 Antigravity 本机服务状态，请稍后重试。"); }
    }

    internal static bool IsAntigravityServer(string name, string path, string command)
    {
        name = (name ?? "").ToLowerInvariant();
        string identity = ((path ?? "") + " " + (command ?? "")).ToLowerInvariant();
        return name.StartsWith("language_server", StringComparison.Ordinal) && identity.Contains("antigravity");
    }

    internal static string CommandToken(string command)
    {
        var match = Regex.Match(command ?? "", "(?:^|\\s)--csrf_token(?:=|\\s+)(?:\"([^\"]+)\"|([^\\s\"]+))", RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        string token = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return token.Length <= 512 && token.IndexOfAny(new[] { '\r', '\n' }) < 0 ? token : null;
    }

    internal static string AuthenticationError(bool usesStdin)
    {
        return usesStdin
            ? "已发现 Antigravity 语言服务，但此版本通过标准输入传递认证信息，不再提供 --csrf_token。当前 RPC 采集方式不兼容；请使用已验证的额度 JSON 作为备用。"
            : "已发现 Antigravity 语言服务，但无法从进程参数读取 CSRF 令牌。请确认使用同一 Windows 用户运行，并检查客户端版本兼容性。";
    }

    static List<Server> DiscoverServers()
    {
        var result = new List<Server>();
        var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(3), ReturnImmediately = false };
        using (var search = new ManagementObjectSearcher(new ManagementScope("root\\cimv2"),
            new ObjectQuery("SELECT ProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process WHERE Name LIKE 'language_server%'"), options))
        using (var rows = search.Get())
            foreach (ManagementObject process in rows)
                using (process)
                {
                    string command = process["CommandLine"] as string;
                    if (!IsAntigravityServer(process["Name"] as string, process["ExecutablePath"] as string, command)) continue;
                    string token = CommandToken(command);
                    result.Add(new Server { Pid = Convert.ToInt32(process["ProcessId"]), Token = token,
                        UsesStdinAuthentication = (command ?? "").Contains("--read_host_bridge_token_from_stdin") });
                    if (result.Count >= 8) break;
                }
        return result;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    static Dictionary<int, List<int>> ListeningPorts()
    {
        // IPv4 TCP_TABLE_OWNER_PID_LISTENER rows: state/address/port/remoteAddress/remotePort/pid.
        int size = 0;
        uint status = GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
        if (status != 122 && status != 0) throw new InvalidOperationException();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (size < 4 || size > 16 * 1024 * 1024) throw new InvalidOperationException();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int capacity = size;
                status = GetExtendedTcpTable(buffer, ref size, false, 2, 3, 0);
                if (status == 122) continue;
                if (status != 0) throw new InvalidOperationException();
                int count = Marshal.ReadInt32(buffer);
                if (count < 0 || count > (capacity - 4) / 24) throw new InvalidOperationException();
                var result = new Dictionary<int, List<int>>();
                for (int i = 0; i < count; i++)
                {
                    IntPtr row = IntPtr.Add(buffer, 4 + i * 24);
                    int address = Marshal.ReadInt32(row, 4);
                    // Only wildcard or loopback listeners can serve a loopback request.
                    if (address != 0 && (address & 255) != 127) continue;
                    int port = (Marshal.ReadByte(row, 8) << 8) | Marshal.ReadByte(row, 9);
                    int pid = Marshal.ReadInt32(row, 20);
                    List<int> values;
                    if (!result.TryGetValue(pid, out values)) result[pid] = values = new List<int>();
                    if (port > 0 && !values.Contains(port)) values.Add(port);
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new InvalidOperationException();
    }

    internal static string Request(int port, string scheme, string method, string token, int timeout)
    {
        if (port < 1 || port > 65535 || (scheme != "http" && scheme != "https") ||
            (method != "GetUserStatus" && method != "GetCommandModelConfigs")) throw new ArgumentException();
        var request = (HttpWebRequest)WebRequest.Create(scheme + "://127.0.0.1:" + port + ServicePath + method);
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Method = "POST";
        request.ContentType = "application/json";
        request.Headers["Connect-Protocol-Version"] = "1";
        request.Headers["X-Codeium-Csrf-Token"] = token;
        request.Timeout = timeout;
        request.ReadWriteTimeout = timeout;
        request.KeepAlive = false;
        // Scoped to this loopback request; never changes global TLS validation.
        if (scheme == "https") request.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => true;
        byte[] body = Encoding.UTF8.GetBytes("{\"metadata\":{\"ideName\":\"antigravity\",\"extensionName\":\"antigravity\",\"locale\":\"en\"}}");
        request.ContentLength = body.Length;
        // Timeout/ReadWriteTimeout alone reset between operations; Abort also bounds slow streams.
        using (var deadline = new System.Threading.Timer(state => request.Abort(), null, timeout, System.Threading.Timeout.Infinite))
        {
            using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaxResponseBytes) throw new IOException();
                using (var stream = response.GetResponseStream())
                using (var bytes = new MemoryStream())
                {
                    byte[] chunk = new byte[8192];
                    int read;
                    while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        if (bytes.Length + read > MaxResponseBytes) throw new IOException();
                        bytes.Write(chunk, 0, read);
                    }
                    return Encoding.UTF8.GetString(bytes.ToArray());
                }
            }
        }
    }

    internal static string ParseQuota(string payload, DateTimeOffset now)
    {
        try
        {
            var json = new JavaScriptSerializer { MaxJsonLength = MaxResponseBytes, RecursionLimit = 32 };
            var root = json.DeserializeObject(payload) as Map;
            var status = Child(root, "userStatus");
            var config = Child(status, "cascadeModelConfigData") ?? Child(root, "cascadeModelConfigData") ?? root;
            var models = Value(config, "clientModelConfigs") as object[];
            var ag = new Map();
            foreach (string family in new[] { "gemini", "claude" })
                foreach (string field in new[] { "5h", "weekly", "5h_reset", "weekly_reset" }) ag[family + "_" + field] = null;
            bool found = false;
            foreach (object item in models ?? new object[0])
            {
                var model = item as Map;
                var quota = Child(model, "quotaInfo");
                string label = ((Value(model, "label") as string) ?? "").ToLowerInvariant();
                string family = label.Contains("gemini") ? "gemini" : label.Contains("claude") || label.Contains("gpt") ? "claude" : null;
                object raw = Value(quota, "remainingFraction");
                if (family == null || !(raw is int || raw is long || raw is double || raw is decimal)) continue;
                double fraction = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                if (Double.IsNaN(fraction) || Double.IsInfinity(fraction) || fraction < 0 || fraction > 1) continue;
                double pct = Math.Round(fraction * 100, 1);
                string key = family + "_5h";
                if (ag[key] != null && Convert.ToDouble(ag[key]) <= pct) continue;
                ag[key] = pct;
                ag[key + "_reset"] = ResetText(Value(quota, "resetTime") as string, now);
                found = true;
            }
            if (!found) return Failure("Antigravity 接口未返回可识别的 Gemini 或 Claude/GPT 额度。");
            return json.Serialize(new { type = "usage", source = "antigravity", retrieval = "local_service", updated_at = now.ToString("o"), antigravity = ag });
        }
        catch (ArgumentException) { return Failure("Antigravity 返回的额度数据不是有效 JSON。"); }
        catch (InvalidOperationException) { return Failure("Antigravity 返回的额度数据格式不受支持。"); }
    }

    internal static string ResetText(string raw, DateTimeOffset now)
    {
        DateTimeOffset reset;
        if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out reset)) return null;
        double minutes = Math.Ceiling((reset - now).TotalMinutes);
        if (minutes <= 0) return "0m";
        if (minutes > 365 * 24 * 60) return null;
        int total = (int)minutes;
        return total >= 1440 ? (total / 1440) + "d " + ((total % 1440) / 60) + "h"
            : (total / 60) + "h " + (total % 60).ToString("00", CultureInfo.InvariantCulture) + "m";
    }

    static object Value(Map map, string key) { object value; return map != null && map.TryGetValue(key, out value) ? value : null; }
    static Map Child(Map map, string key) { return Value(map, key) as Map; }
    static string Failure(string message) { return new JavaScriptSerializer().Serialize(new { type = "usage", source = "antigravity", error = message }); }
}
