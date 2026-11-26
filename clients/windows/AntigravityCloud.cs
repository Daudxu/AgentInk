using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class AntigravityCloud
{
    // Google OAuth 2.0 desktop (installed-app) client credentials used exclusively by the optional
    // Antigravity Cloud sign-in flow (OAuth authorization + token refresh) to query Google Cloud Code
    // quota endpoints (`loadCodeAssist` and `fetchAvailableModels`).
    //
    // Hardcoded credentials are intentionally omitted from source control. To enable Google sign-in,
    // provide your own Google Cloud OAuth Desktop Client ID and Client Secret via either:
    //   1) Environment variables: AGENTINK_GOOGLE_CLIENT_ID and AGENTINK_GOOGLE_CLIENT_SECRET
    //   2) Local config file: %LocalAppData%\EInkMonitorManager\AntigravityCloud\settings.json
    //      using keys "clientId" and "clientSecret" (user tokens remain DPAPI-encrypted locally).
    const string EnvClientId = "AGENTINK_GOOGLE_CLIENT_ID";
    const string EnvClientSecret = "AGENTINK_GOOGLE_CLIENT_SECRET";
    const string TokenUrl = "https://oauth2.googleapis.com/token";
    const string CloudBase = "https://cloudcode-pa.googleapis.com/v1internal:";
    const int MaxBytes = 1024 * 1024;
    static readonly object Gate = new object();
    static CancellationTokenSource login;
    static string proxy;
    static string configuredClientId;
    static string configuredClientSecret;
    static Map credentials;
    static bool loaded;
    static string lastMessage = "尚未登录 Google。";

    static string Root { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EInkMonitorManager", "AntigravityCloud"); } }
    static string TokenPath { get { return Path.Combine(Root, "credentials.dpapi"); } }
    static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 32 }; }
    static object Value(Map map, string key) { object value; return map != null && map.TryGetValue(key, out value) ? value : null; }
    static string Text(Map map, string key) { return Value(map, key) as string; }

    static string ResolveClientId()
    {
        string env = Environment.GetEnvironmentVariable(EnvClientId);
        return !String.IsNullOrWhiteSpace(env) ? env.Trim() : (configuredClientId ?? "").Trim();
    }

    static string ResolveClientSecret()
    {
        string env = Environment.GetEnvironmentVariable(EnvClientSecret);
        return !String.IsNullOrWhiteSpace(env) ? env.Trim() : (configuredClientSecret ?? "").Trim();
    }

    static void RequireOAuthClient(out string clientId, out string clientSecret)
    {
        clientId = ResolveClientId();
        clientSecret = ResolveClientSecret();
        if (String.IsNullOrEmpty(clientId) || String.IsNullOrEmpty(clientSecret))
            throw new InvalidOperationException("未配置 Google OAuth Client ID / Client Secret。请在环境变量 AGENTINK_GOOGLE_CLIENT_ID、AGENTINK_GOOGLE_CLIENT_SECRET 或 settings.json 中填写后再登录。");
    }

    static void Load()
    {
        if (loaded) return;
        proxy = "system";
        if (File.Exists(Path.Combine(Root, "settings.json")))
        {
            try
            {
                var settings = Json().DeserializeObject(File.ReadAllText(Path.Combine(Root, "settings.json"))) as Map;
                proxy = NormalizeProxy(Text(settings, "proxy"));
                configuredClientId = Text(settings, "clientId");
                configuredClientSecret = Text(settings, "clientSecret");
            }
            catch (Exception e) { if (!(e is IOException || e is ArgumentException || e is InvalidOperationException || e is UnauthorizedAccessException)) throw; }
        }
        if (File.Exists(TokenPath))
        {
            try { credentials = ReadCredentials(TokenPath); lastMessage = "已保存 Google 授权。"; }
            catch (Exception e)
            {
                if (!(e is IOException || e is CryptographicException || e is ArgumentException || e is InvalidOperationException || e is UnauthorizedAccessException)) throw;
                lastMessage = "无法读取已保存的授权，请重新登录 Google。";
            }
        }
        loaded = true;
    }

    public static string Status()
    {
        lock (Gate)
        {
            Load();
            return Json().Serialize(new { type = "antigravityAuth", ok = true,
                signedIn = credentials != null, loginPending = login != null && !login.IsCancellationRequested,
                proxy = proxy, message = lastMessage });
        }
    }

    public static string SaveProxy(string setting)
    {
        lock (Gate)
        {
            Load();
            string normalized = NormalizeProxy(setting);
            Directory.CreateDirectory(Root);
            var settingsMap = new Map { { "proxy", normalized } };
            if (!String.IsNullOrWhiteSpace(configuredClientId)) settingsMap["clientId"] = configuredClientId;
            if (!String.IsNullOrWhiteSpace(configuredClientSecret)) settingsMap["clientSecret"] = configuredClientSecret;
            AtomicWrite(Path.Combine(Root, "settings.json"), Encoding.UTF8.GetBytes(Json().Serialize(settingsMap)));
            proxy = normalized;
            lastMessage = "网络设置已保存，下次云端请求生效。";
            return Status();
        }
    }

    internal static string NormalizeProxy(string setting)
    {
        setting = (setting ?? "system").Trim();
        if (setting == "system" || setting == "direct") return setting;
        Uri uri;
        if (!Uri.TryCreate(setting, UriKind.Absolute, out uri) || uri.Scheme != "http" ||
            String.IsNullOrEmpty(uri.Host) || !String.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
            !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("代理请填 HTTP 地址，例如 http://127.0.0.1:7890；不支持 SOCKS、账号密码或路径。");
        return uri.AbsoluteUri;
    }

    public static string Logout()
    {
        lock (Gate)
        {
            Load();
            if (login != null) login.Cancel();
            if (File.Exists(TokenPath)) File.Delete(TokenPath);
            credentials = null;
            lastMessage = "已退出并清除此程序保存的 Google 授权。";
            return Status();
        }
    }

    public static string CancelLogin()
    {
        lock (Gate)
        {
            if (login != null) login.Cancel();
            lastMessage = "Google 登录已取消。";
            return Status();
        }
    }

    public static string Login()
    {
        CancellationTokenSource pending;
        string clientId, clientSecret;
        lock (Gate)
        {
            Load();
            if (login != null) return Status();
            try { RequireOAuthClient(out clientId, out clientSecret); }
            catch (InvalidOperationException e) { lastMessage = e.Message; return Status(); }
            login = pending = new CancellationTokenSource();
            lastMessage = "请在系统浏览器完成 Google 授权，最多等待 3 分钟。";
        }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string redirect = "http://127.0.0.1:" + port + "/callback";
            string state = RandomText(), verifier = RandomText();
            string scope = "https://www.googleapis.com/auth/cloud-platform https://www.googleapis.com/auth/userinfo.email https://www.googleapis.com/auth/userinfo.profile https://www.googleapis.com/auth/cclog https://www.googleapis.com/auth/experimentsandconfigs";
            string url = "https://accounts.google.com/o/oauth2/v2/auth?" + Form(new Map {
                {"client_id", clientId}, {"redirect_uri",redirect}, {"response_type","code"},
                {"scope",scope}, {"access_type","offline"}, {"prompt","consent"},
                {"state",state}, {"code_challenge",PkceChallenge(verifier)}, {"code_challenge_method","S256"} });
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            string code = WaitForCode(listener, state, pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            string proxySnapshot;
            lock (Gate) { proxySnapshot = proxy; }
            var token = Post(TokenUrl, Form(new Map { {"client_id",clientId}, {"client_secret",clientSecret},
                {"code",code}, {"redirect_uri",redirect}, {"grant_type","authorization_code"}, {"code_verifier",verifier} }),
                "application/x-www-form-urlencoded", null, proxySnapshot);
            var saved = TokenData(token, null);
            lock (Gate)
            {
                pending.Token.ThrowIfCancellationRequested();
                SaveCredentials(TokenPath, saved);
                credentials = saved;
                lastMessage = "Google 登录授权已保存；额度接口的访问权限还需实际查询验证。";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            lock (Gate) { if (!pending.IsCancellationRequested) lastMessage = Friendly(e, "Google 登录失败"); }
        }
        finally
        {
            listener.Stop();
            lock (Gate) { if (login == pending) login = null; }
            pending.Dispose();
        }
        return Status();
    }

    static string WaitForCode(TcpListener listener, string state, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 180000)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!listener.Pending()) { cancellation.WaitHandle.WaitOne(100); continue; }
            using (var client = listener.AcceptTcpClient())
            using (var deadline = new Timer(ignored => client.Close(), null, 2000, Timeout.Infinite))
            {
                client.ReceiveTimeout = 1000;
                client.SendTimeout = 1000;
                using (var stream = client.GetStream())
                {
                    try
                    {
                        var bytes = new List<byte>();
                        int b;
                        while (bytes.Count < 8192 && (b = stream.ReadByte()) >= 0)
                        {
                            bytes.Add((byte)b);
                            int n = bytes.Count;
                            if (n >= 4 && bytes[n-4] == 13 && bytes[n-3] == 10 && bytes[n-2] == 13 && bytes[n-1] == 10) break;
                        }
                        string first = Encoding.ASCII.GetString(bytes.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
                        string[] parts = first.Split(' ');
                        if (parts.Length != 3 || parts[0] != "GET" || bytes.Count >= 8192) { Reply(stream, false); continue; }
                        string code;
                        try { code = CallbackCode(parts[1], state); }
                        catch (ArgumentException) { Reply(stream, false); continue; }
                        catch (OAuthDeniedException) { Reply(stream, false); throw; }
                        Reply(stream, true);
                        return code;
                    }
                    catch (IOException) { }
                }
            }
        }
        throw new TimeoutException();
    }

    static void Reply(Stream stream, bool ok)
    {
        byte[] body = Encoding.UTF8.GetBytes(ok ? "Google authorization received. Return to E-Ink Monitor Manager." : "Invalid authorization callback. Return to the app and retry login.");
        byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + (ok ? "200 OK" : "400 Bad Request") + "\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
        stream.Write(header, 0, header.Length); stream.Write(body, 0, body.Length);
    }

    internal static string CallbackCode(string target, string expectedState)
    {
        if (target == null || !target.StartsWith("/callback?", StringComparison.Ordinal)) throw new ArgumentException("无效的授权回调路径。");
        var query = HttpUtility.ParseQueryString(target.Substring(target.IndexOf('?') + 1));
        var states = query.GetValues("state");
        var codes = query.GetValues("code");
        if (states == null || states.Length != 1 || states[0] != expectedState)
            throw new ArgumentException("授权回调验证失败或用户未授权，请重新登录。");
        if (query["error"] != null) throw new OAuthDeniedException();
        if (codes == null || codes.Length != 1 || String.IsNullOrEmpty(codes[0]) || codes[0].Length > 4096)
            throw new ArgumentException("授权回调验证失败或用户未授权，请重新登录。");
        return codes[0];
    }

    static string RandomText() { byte[] bytes = new byte[32]; using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes); return Base64Url(bytes); }
    static string Base64Url(byte[] bytes) { return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_'); }
    internal static string PkceChallenge(string verifier) { using (var hash = SHA256.Create()) return Base64Url(hash.ComputeHash(Encoding.ASCII.GetBytes(verifier))); }
    static string Form(Map values)
    {
        var parts = new List<string>();
        foreach (var entry in values) parts.Add(Uri.EscapeDataString(entry.Key) + "=" + Uri.EscapeDataString(Convert.ToString(entry.Value, CultureInfo.InvariantCulture)));
        return String.Join("&", parts);
    }

    internal static void SaveCredentials(string path, Map token)
    {
        byte[] bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(Json().Serialize(token)), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        AtomicWrite(path, bytes);
    }
    internal static Map ReadCredentials(string path)
    {
        byte[] encrypted = File.ReadAllBytes(path);
        if (encrypted.Length > 65536) throw new ArgumentException();
        return Json().DeserializeObject(Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser))) as Map;
    }
    static void AtomicWrite(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    static Map TokenData(Map response, string previousRefresh)
    {
        string access = Text(response, "access_token"), refresh = Text(response, "refresh_token") ?? previousRefresh;
        double seconds;
        if (String.IsNullOrEmpty(access) || String.IsNullOrEmpty(refresh) ||
            !Double.TryParse(Convert.ToString(Value(response, "expires_in"), CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) ||
            Double.IsNaN(seconds) || seconds < 1 || seconds > 31536000) throw new InvalidOperationException("Google 未返回可用的持续授权，请重新登录。");
        return new Map { {"access",access}, {"refresh",refresh}, {"expires",DateTimeOffset.UtcNow.AddSeconds(seconds).ToString("o")} };
    }
    static string AccessToken()
    {
        lock (Gate)
        {
            Load();
            if (credentials == null) throw new InvalidOperationException("请先在数据源页登录 Google。");
            DateTimeOffset expiry;
            if (!DateTimeOffset.TryParse(Text(credentials, "expires"), out expiry) || expiry <= DateTimeOffset.UtcNow.AddMinutes(2))
            {
                string clientId, clientSecret;
                RequireOAuthClient(out clientId, out clientSecret);
                var response = Post(TokenUrl, Form(new Map { {"client_id",clientId}, {"client_secret",clientSecret},
                    {"grant_type","refresh_token"}, {"refresh_token",Text(credentials,"refresh")} }), "application/x-www-form-urlencoded", null, proxy);
                var updated = TokenData(response, Text(credentials,"refresh"));
                SaveCredentials(TokenPath, updated);
                credentials = updated;
            }
            return Text(credentials, "access");
        }
    }

    public static bool HasCredentials { get { lock (Gate) { Load(); return credentials != null; } } }
    public static string ReadJson()
    {
        try
        {
            string access = AccessToken(), network;
            lock (Gate) { network = proxy; }
            var info = Post(CloudBase + "loadCodeAssist", "{\"metadata\":{\"ideType\":\"ANTIGRAVITY\"}}", "application/json", access, network);
            object project = Value(info, "cloudaicompanionProject");
            var projectMap = project as Map;
            string projectId = project as string ?? Text(projectMap, "id");
            var body = new Map();
            if (!String.IsNullOrEmpty(projectId)) body["project"] = projectId;
            Map models;
            try { models = Post(CloudBase + "fetchAvailableModels", Json().Serialize(body), "application/json", access, network); }
            catch (HttpFailure error)
            {
                if (error.Code == 403) return Failure(DescribeQuotaDenied(info, !String.IsNullOrEmpty(projectId)));
                throw;
            }
            return ParseModels(Json().Serialize(models), DateTimeOffset.UtcNow);
        }
        catch (Exception e) { return Failure(Friendly(e, "Google 云端额度读取失败")); }
    }

    internal static string DescribeQuotaDenied(Map info, bool hasProject)
    {
        bool unsupported = false;
        foreach (object item in Value(info, "ineligibleTiers") as object[] ?? new object[0])
            if (Object.Equals(Value(item as Map, "reasonCode"), "UNSUPPORTED_CLIENT")) unsupported = true;
        return "Google 登录授权已保存，但 fetchAvailableModels 拒绝额度查询（HTTP 403）。" +
            (!hasProject ? "loadCodeAssist 未返回项目 ID。" : "") +
            (unsupported ? "Google 的资格检查包含 UNSUPPORTED_CLIENT；当前 Cloud Code 采集路径尚不能查询本次授权的额度。" : "请检查此账号与客户端的额度接口访问资格。") +
            "这不代表已确认订阅失效，也不能仅靠登录成功判断额度可用。";
    }

    internal static string ParseModels(string payload, DateTimeOffset now)
    {
        try
        {
            var root = Json().DeserializeObject(payload) as Map;
            var models = Value(root, "models") as Map;
            var configs = new List<object>();
            foreach (var entry in models ?? new Map())
            {
                var model = entry.Value as Map;
                if (Object.Equals(Value(model, "isInternal"), true)) continue;
                configs.Add(new Map { {"label",entry.Key}, {"quotaInfo",Value(model, "quotaInfo")} });
            }
            var parsed = Json().DeserializeObject(AntigravityProvider.ParseQuota(Json().Serialize(new { clientModelConfigs = configs }), now)) as Map;
            if (!parsed.ContainsKey("error"))
            {
                parsed["retrieval"] = "google_cloud";
                parsed["notice"] = "Google 云端模型额度；未提供独立 Weekly，显示 —。";
            }
            return Json().Serialize(parsed);
        }
        catch (ArgumentException) { return Failure("Google 云端额度数据格式无效。"); }
        catch (InvalidOperationException) { return Failure("Google 云端额度数据格式不受支持。"); }
    }

    internal sealed class HttpFailure : Exception { internal int Code; internal HttpFailure(int code) { Code = code; } }
    internal sealed class OAuthDeniedException : Exception { }
    static Map Post(string url, string body, string contentType, string access, string network)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Method = "POST"; request.ContentType = contentType;
        request.AllowAutoRedirect = false;
        request.Timeout = 10000; request.ReadWriteTimeout = 10000;
        request.UserAgent = "EInkMonitorManager/1.5";
        request.Proxy = network == "direct" ? null : network == "system" ? WebRequest.GetSystemWebProxy() : new WebProxy(network);
        if (!String.IsNullOrEmpty(access)) request.Headers["Authorization"] = "Bearer " + access;
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        request.ContentLength = bytes.Length;
        using (var deadline = new Timer(state => request.Abort(), null, 10000, Timeout.Infinite))
        {
            try
            {
                using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300) throw new HttpFailure((int)response.StatusCode);
                    if (response.ContentLength > MaxBytes) throw new InvalidOperationException("Google 响应超过大小限制。");
                    using (var stream = response.GetResponseStream())
                    using (var buffer = new MemoryStream())
                    {
                        byte[] chunk = new byte[8192]; int read;
                        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                        {
                            if (buffer.Length + read > MaxBytes) throw new InvalidOperationException("Google 响应超过大小限制。");
                            buffer.Write(chunk,0,read);
                        }
                        var result = Json().DeserializeObject(Encoding.UTF8.GetString(buffer.ToArray())) as Map;
                        if (result == null) throw new InvalidOperationException("Google 响应格式不受支持。");
                        return result;
                    }
                }
            }
            catch (WebException e)
            {
                var response = e.Response as HttpWebResponse;
                if (response != null) { int code = (int)response.StatusCode; response.Close(); throw new HttpFailure(code); }
                throw;
            }
        }
    }
    static string Friendly(Exception error, string prefix)
    {
        var http = error as HttpFailure;
        if (http != null) return prefix + "（HTTP " + http.Code + "）。" + (http.Code == 400 || http.Code == 401 ? "授权可能已失效，请重新登录。" : http.Code == 403 ? "请检查账号权限及该 OAuth 客户端是否获准访问。" : "请稍后重试。");
        var web = error as WebException;
        if (web != null) return prefix + "（网络 " + web.Status + "）。请检查 DNS、网络和代理设置。";
        if (error is TimeoutException) return "Google 登录等待超时，请重新登录。";
        if (error is OAuthDeniedException) return "Google 授权未完成或已被拒绝，请重新登录。";
        if (error is SocketException) return prefix + "：无法创建本机授权回调，请检查系统网络权限。";
        if (error is CryptographicException) return prefix + "：Windows 无法加密或解密授权凭据。";
        if (error is IOException || error is UnauthorizedAccessException) return prefix + "：无法访问本程序配置或网络连接中断。";
        return prefix + "，请检查授权状态或重试。";
    }
    static string Failure(string message) { return Json().Serialize(new {type="usage", source="antigravity",error=message}); }
}
