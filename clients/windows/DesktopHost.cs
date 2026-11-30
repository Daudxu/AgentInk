using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Windows.Devices.Bluetooth.Advertisement;

internal static class DesktopHost
{
    [STAThread]
    internal static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new ManagerWindow()) Application.Run(window);
    }
}

internal sealed class ManagerWindow : Form
{
    private const string Page = "https://eink.localhost/ui.html";
    private readonly WebView2 browser = new WebView2();
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private bool scanning;
    private readonly BleDisplay ble = new BleDisplay();
    private NotifyIcon trayIcon;
    private bool exiting;

    internal ManagerWindow()
    {
        Text = "E-Ink Monitor Manager";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1360, 910);
        MinimumSize = new Size(760, 550);
        browser.Dock = DockStyle.Fill;
        Controls.Add(browser);
        SetupTray();
        Shown += Start;
        FormClosing += (s, e) => {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (trayIcon != null) trayIcon.ShowBalloonTip(1500, "E-Ink Monitor Manager", "已最小化到系统托盘并保持后台同步", ToolTipIcon.Info);
            }
        };
        FormClosed += (s, e) => {
            if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); }
            Task.Run(() => AntigravityCloud.CancelLogin());
        };
    }

    private void SetupTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主界面", null, (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
        menu.Items.Add("立即同步数据", null, (s, e) => {
            if (browser.CoreWebView2 != null) browser.CoreWebView2.PostWebMessageAsJson("{\"type\":\"traySync\"}");
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出程序", null, (s, e) => { exiting = true; Close(); });
        trayIcon = new NotifyIcon {
            Icon = SystemIcons.Application,
            Text = "E-Ink Monitor Manager",
            ContextMenuStrip = menu,
            Visible = true
        };
        trayIcon.DoubleClick += (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
    }

    private static bool GetStartupEnabled()
    {
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run", false))
            return key != null && key.GetValue("EInkMonitorManager") != null;
    }

    private static void SetStartupEnabled(bool enable)
    {
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run", true))
        {
            if (key == null) return;
            if (enable) key.SetValue("EInkMonitorManager", "\"" + Application.ExecutablePath + "\"");
            else key.DeleteValue("EInkMonitorManager", false);
        }
    }




    private async void Start(object sender, EventArgs args)
    {
        try
        {
            string web = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web");
            if (!File.Exists(Path.Combine(web, "ui.html")))
                throw new FileNotFoundException("缺少 web\\ui.html。请将发布包完整解压到同一个文件夹。");
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EInkMonitorManager", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, profile);
            await browser.EnsureCoreWebView2Async(env);
            var core = browser.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("eink.localhost", web, CoreWebView2HostResourceAccessKind.Deny);
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (s, e) => e.Cancel = !String.Equals(e.Uri, Page, StringComparison.Ordinal);
            core.NewWindowRequested += (s, e) => { e.Handled = true; };
            core.DownloadStarting += SaveDownload;
            core.WebMessageReceived += Receive;
            core.Navigate(Page);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            MessageBox.Show(this, "启动桌面窗口失败，请检查 Microsoft Edge WebView2 Runtime 和程序文件。\n\n" +
                ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private void SaveDownload(object sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var deferral = e.GetDeferral();
        e.Handled = true;
        BeginInvoke(new Action(() =>
        {
            try
            {
                using (var dialog = new SaveFileDialog { Title = "导出墨水屏预览", Filter = "PNG 图片 (*.png)|*.png",
                    FileName = "EInk-400x300.png", DefaultExt = "png" })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) e.ResultFilePath = dialog.FileName;
                    else e.Cancel = true;
                }
            }
            finally { deferral.Complete(); }
        }));
    }

    private async void Receive(object sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != Page) return;
        string message;
        try { message = args.TryGetWebMessageAsString(); }
        catch (ArgumentException) { return; }
        string response;
        try
        {
            if (message == "scan")
            {
                if (scanning) return;
                scanning = true;
                try { response = await Task.Run(() => DeviceDiscovery.ReadAsync()); }
                finally { scanning = false; }
            }
            else if (message == "restoreBle") {
                bool active = await ble.Restore();
                response = json.Serialize(new {type="ble",ok=active,connected=active,silent=true,message=active?"已连接已配对的墨水屏。":"等待蓝牙墨水屏。"});
            }
            else if (message == "resetBle") {
                await ble.Reset();
                response = json.Serialize(new {type="ble", ok=true, connected=false, message="已断开并清除本地蓝牙缓存，请重新扫描。"});
            }
            else if (message.StartsWith("pair ", StringComparison.Ordinal)) {
                await ble.Pair(message.Substring(5));
                response = json.Serialize(new {type="ble", ok=true, connected=ble.Connected, message="设备已配对并连接"});
            }
            else if (message.StartsWith("bleFrame ", StringComparison.Ordinal)) {
                await ble.Send(message.Substring(9), pct => {
                    if (!IsDisposed && browser.CoreWebView2 != null)
                        BeginInvoke(new Action(() => {
                            if (!IsDisposed && browser.CoreWebView2 != null)
                                browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { type = "bleProgress", percent = pct }));
                        }));
                });
                response = json.Serialize(new {type="screen", ok=true, connected=ble.Connected, message="设备已确认画面"});
            }
            else if (message == "getStartup") response = json.Serialize(new { type = "startup", enabled = GetStartupEnabled() });
            else if (message.StartsWith("setStartup ", StringComparison.Ordinal)) {
                bool on = message.Substring("setStartup ".Length).Trim() == "1";
                SetStartupEnabled(on);
                response = json.Serialize(new { type = "startup", enabled = GetStartupEnabled() });
            }
            else if (message == "getAntigravityCloud") response = await Task.Run(() => AntigravityCloud.Status());
            else if (message == "loginAntigravityCloud") response = await Task.Run(() => AntigravityCloud.Login());
            else if (message == "cancelAntigravityCloud") response = await Task.Run(() => AntigravityCloud.CancelLogin());
            else if (message == "logoutAntigravityCloud") response = await Task.Run(() => AntigravityCloud.Logout());
            else if (message.StartsWith("proxyAntigravityCloud ", StringComparison.Ordinal))
                response = await Task.Run(() => AntigravityCloud.SaveProxy(message.Substring("proxyAntigravityCloud ".Length)));
            else if (message == "readAntigravity") response = await Task.Run(() => UsageProvider.ReadAntigravityJson());
            else if (message == "readCursor") response = await Task.Run(() => UsageProvider.ReadCursorJson());
            else if (message == "readCodex")
                response = await Task.Run(() => UsageProvider.ReadCodexJson());
            else if (message == "importUsage" || message == "chooseCursor" || message == "chooseAntigravity")
            {
                using (var dialog = new OpenFileDialog { Title = "导入用量 JSON", Filter = "用量文件 (*.json)|*.json" })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        string file = dialog.FileName;
                        response = await Task.Run(() => message == "chooseAntigravity" ? UsageProvider.SetAntigravityFile(file) : message == "chooseCursor" ? UsageProvider.SetCursorFile(file) : UsageProvider.ReadFileJson(file));
                    }
                    else response = json.Serialize(new { type = "usage", source = message == "chooseAntigravity" ? "antigravity" : message == "chooseCursor" ? "cursor" : "file", cancelled = true });
                }
            }
            else if (message.StartsWith("screen ", StringComparison.Ordinal))
                response = await Task.Run(() => WifiDisplay.Send(message));
            else return;
        }
        catch (Exception ex)
        {
            if (message.Contains("AntigravityCloud"))
                response = json.Serialize(new {type="antigravityAuth",ok=false,message=ex is ArgumentException ? "代理地址无效。请使用不含账号密码的 HTTP 代理，例如 http://127.0.0.1:7890。" : "Google 授权或配置操作失败，请检查网络和本机配置访问权限。"});
            else if (message == "scan")
                response = json.Serialize(new { type = "devices", ports = new string[0], bluetooth = new string[0], error = ex.Message });
            else if (message.StartsWith("screen ", StringComparison.Ordinal))
                response = json.Serialize(new { type = "screen", ok = false, message = ex.Message });
            else if (message.StartsWith("pair ") || message.StartsWith("bleFrame ")) response = json.Serialize(new {type=message.StartsWith("pair ") ? "ble":"screen",ok=false,connected=ble.Connected,message=ex.Message});
            else response = json.Serialize(new { type = "usage", source = (message == "readAntigravity" || message == "chooseAntigravity") ? "antigravity" : (message == "readCursor" || message == "chooseCursor") ? "cursor" : message == "readCodex" ? "codex" : "file", error = ex.Message });
        }
        if (!IsDisposed && browser.CoreWebView2 != null)
            browser.CoreWebView2.PostWebMessageAsJson(response);
    }
}

internal static class DeviceDiscovery
{
    internal static async Task<string> ReadAsync()
    {
        string[] ports = SerialPort.GetPortNames().OrderBy(name => name).ToArray();
        var names = new Dictionary<ulong, string>();
        string error = null;
        try
        {
            var found = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            Windows.Foundation.TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs> handler = (s, e) =>
            {
                string name = e.Advertisement.LocalName;
                if (e.Advertisement.ServiceUuids.Contains(new Guid("47b10000-1711-4aa0-aabb-001122334455"))) name = "EInkMonitor";
                if (!String.IsNullOrWhiteSpace(name))
                {
                    lock (names) names[e.BluetoothAddress] = name;
                    if (name.StartsWith("EInkMonitor", StringComparison.OrdinalIgnoreCase)) found.TrySetResult(true);
                }
            };
            watcher.Received += handler;
            try
            {
                watcher.Start();
                if (await Task.WhenAny(found.Task, Task.Delay(6000)).ConfigureAwait(false) == found.Task)
                    await Task.Delay(300).ConfigureAwait(false);
                if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Aborted)
                    error = "Windows 无法完成蓝牙扫描，请检查蓝牙开关与权限。";
            }
            finally
            {
                if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
                watcher.Received -= handler;
            }
        }
        catch (Exception ex) { error = "蓝牙扫描不可用：" + ex.Message; }
        string[] devices;
        lock (names) devices = names.Values.Distinct().OrderBy(name => name).ToArray();
        lock (names) return new JavaScriptSerializer().Serialize(new { type = "devices", ports, bluetooth = devices, candidates = names.Where(p => p.Value.StartsWith("EInkMonitor", StringComparison.OrdinalIgnoreCase)).Select(p => new {id=p.Key.ToString("X12"),name=p.Value}).ToArray(), error });
    }
}



