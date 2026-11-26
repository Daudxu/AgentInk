using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class AntigravityCli
{
    const int MaxChars = 1024 * 1024;
    static readonly object Gate = new object();
    static JavaScriptSerializer Json() { return new JavaScriptSerializer {MaxJsonLength=MaxChars,RecursionLimit=32}; }
    static object Value(Map map,string key) { object value; return map!=null && map.TryGetValue(key,out value) ? value : null; }
    static Map Child(Map map,string key) { return Value(map,key) as Map; }
    public static string ReadJson()
    {
        lock(Gate)
        {
            try
            {
                string exe=FindExecutable();
                if(exe==null) return Failure("未发现官方 agy CLI，请安装并登录后重试。");
                var status=Json().DeserializeObject(AntigravityCloud.Status()) as Map;
                string network=Value(status,"proxy") as string ?? "system";
                var start=new ProcessStartInfo(exe,"-p \"/quota\" --output-format json --print-timeout 15s") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                    StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,
                    WorkingDirectory=Path.GetTempPath()
                };
                ConfigureProxy(start,network);
                using(var process=new Process {StartInfo=start})
                {
                    process.Start();
                    var output=Task.Run(()=>Capture(process,process.StandardOutput));
                    var errors=Task.Run(()=>Capture(process,process.StandardError));
                    if(!process.WaitForExit(20000)) {
                        try {process.Kill();} catch(InvalidOperationException) { }
                        process.WaitForExit(2000);
                        return Failure("官方 CLI /quota 查询超时，请检查 CLI 登录状态及代理设置。");
                    }
                    if(!Task.WaitAll(new Task[]{output,errors},2000)) return Failure("官方 CLI 输出未能完整读取。");
                    if(process.ExitCode!=0) return Failure("官方 CLI /quota 查询失败，请确认 CLI 已登录并检查所选代理；CLI 账号与网页 Google 授权相互独立。");
                    return ParseJson(output.Result,DateTimeOffset.UtcNow);
                }
            }
            catch(Exception e)
            {
                if(e is OutOfMemoryException) throw;
                return Failure("无法执行官方 CLI 额度查询，请检查 CLI 安装、登录及网络配置。");
            }
        }
    }
    static string Capture(Process process,StreamReader reader)
    {
        var text=new StringBuilder(); var buffer=new char[4096]; int read;
        while((read=reader.Read(buffer,0,buffer.Length))>0) {
            if(text.Length+read>MaxChars) { try {process.Kill();} catch(InvalidOperationException) { } return null; }
            text.Append(buffer,0,read);
        }
        return text.ToString();
    }
    static string FindExecutable()
    {
        string local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"agy","bin","agy.exe");
        if(File.Exists(local)) return local;
        foreach(string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
            try {
                if(!Path.IsPathRooted(folder)) continue;
                string candidate=Path.Combine(folder.Trim('"'),"agy.exe");
                if(File.Exists(candidate)) return candidate;
            } catch(ArgumentException) { }
        }
        return null;
    }
    internal static void ConfigureProxy(ProcessStartInfo start,string network)
    {
        // Go-based agy does not inherit Windows proxy settings automatically.
        foreach(string key in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","NO_PROXY"}) start.EnvironmentVariables.Remove(key);
        start.EnvironmentVariables["NO_PROXY"]="localhost,127.0.0.1,::1";
        Uri route=null;
        if(network=="system") {
            var target=new Uri("https://daily-cloudcode-pa.googleapis.com");
            var proxy=WebRequest.GetSystemWebProxy();
            if(proxy!=null && !proxy.IsBypassed(target)) route=proxy.GetProxy(target);
            if(route!=null && route==target) route=null;
        } else if(network!="direct") route=new Uri(AntigravityCloud.NormalizeProxy(network));
        if(route!=null) {
            start.EnvironmentVariables["HTTPS_PROXY"]=route.AbsoluteUri;
            start.EnvironmentVariables["HTTP_PROXY"]=route.AbsoluteUri;
        }
    }
    internal static string ParseJson(string raw,DateTimeOffset now)
    {
        try
        {
            var root=Json().DeserializeObject(raw ?? "") as Map;
            var command=Child(root,"command");
            string name=Value(command,"name") as string;
            if(!Object.Equals(Value(root,"status"),"SUCCESS") || (name!="usage" && name!="quota"))
                return Failure("官方 CLI 未返回成功的结构化 /quota 结果。");
            var groups=Value(Child(command,"data"),"groups") as object[];
            var ag=new Map();
            foreach(string family in new[]{"gemini","claude"})
                foreach(string field in new[]{"5h","weekly","5h_reset","weekly_reset"}) ag[family+"_"+field]=null;
            bool found=false;
            foreach(object item in groups ?? new object[0])
            {
                var group=item as Map;
                string label=(Value(group,"name") as string ?? "").ToLowerInvariant();
                string family=label.Contains("gemini") ? "gemini" : label.Contains("claude") || label.Contains("gpt") ? "claude" : null;
                if(family==null) continue;
                foreach(object bucketItem in Value(group,"buckets") as object[] ?? new object[0])
                {
                    var bucket=bucketItem as Map;
                    string window=Value(bucket,"window") as string;
                    if(window!="5h" && window!="weekly") continue;
                    object fraction=Value(bucket,"remaining_fraction");
                    if(!(fraction is double || fraction is int || fraction is long || fraction is decimal)) continue;
                    double n=Convert.ToDouble(fraction,CultureInfo.InvariantCulture);
                    if(Double.IsNaN(n)||Double.IsInfinity(n)||n<0||n>1) continue;
                    string key=family+"_"+window;
                    double percent=Math.Round(n*100,1);
                    if(ag[key]!=null && Convert.ToDouble(ag[key])<=percent) continue;
                    ag[key]=percent;
                    ag[key+"_reset"]=AntigravityProvider.ResetText(Value(bucket,"reset_time") as string,now);
                    found=true;
                }
            }
            if(!found) return Failure("官方 CLI 没有返回可识别的分组额度。");
            return Json().Serialize(new {type="usage",source="antigravity",retrieval="official_cli",updated_at=now.ToString("o"),antigravity=ag,
                notice="已读取官方 CLI 当前登录账号的真实分组额度（5H / Weekly）。"});
        }
        catch(ArgumentException) {return Failure("官方 CLI 返回的 JSON 格式无效。");}
        catch(InvalidOperationException) {return Failure("官方 CLI 返回的数据格式不受支持。");}
    }
    static string Failure(string message) {return Json().Serialize(new {type="usage",source="antigravity",error=message});}
}
