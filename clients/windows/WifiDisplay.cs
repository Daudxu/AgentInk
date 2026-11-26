using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

internal static class WifiDisplay
{
    // The caller runs this synchronous request off the UI thread.
    internal static string Send(string command)
    {
        try
        {
            string[] parts = command.Split(new[] { ' ' }, 3);
            IPAddress address;
            if (parts.Length != 3 || !IPAddress.TryParse(parts[1], out address) ||
                address.ToString() != parts[1] || !IsLocalNetwork(address))
                return Result(false, "请输入 ESP32 在局域网中的 IPv4 地址。");
            if (parts[2].Length != 40000)
                return Result(false, "图像尺寸必须为 400 × 300。");
            byte[] pixels = Convert.FromBase64String(parts[2]);
            if (pixels.Length != 30000)
                return Result(false, "黑色和红色图层的数据长度不正确。");

            string boundary = "EInk" + Guid.NewGuid().ToString("N");
            byte[] start = Encoding.ASCII.GetBytes("--" + boundary + "\r\nContent-Disposition: form-data; name=\"frame\"; filename=\"screen.bin\"\r\nContent-Type: application/octet-stream\r\n\r\n");
            byte[] end = Encoding.ASCII.GetBytes("\r\n--" + boundary + "--\r\n");
            var request = (HttpWebRequest)WebRequest.Create("http://" + address + "/api/frame");
            request.Method = "POST";
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            request.ContentType = "multipart/form-data; boundary=" + boundary;
            request.ContentLength = start.Length + pixels.Length + end.Length;
            request.ServicePoint.Expect100Continue = false;
            using (var stream = request.GetRequestStream())
            {
                stream.Write(start, 0, start.Length);
                stream.Write(pixels, 0, pixels.Length);
                stream.Write(end, 0, end.Length);
            }
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.Accepted ||
                    response.Headers["X-EInk-Profile"] != "SSD1683-400x300-v1")
                    return Result(false, "设备返回了未知响应，请核对 IP 和接收固件。");
            }
            return Result(true, "ESP32 已接收画面，墨水屏正在刷新。");
        }
        catch (WebException ex)
        {
            using (var response = ex.Response as HttpWebResponse)
            {
                string detail = response == null ? ex.Status.ToString() :
                    ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
                return Result(false, "发送失败（" + detail + "）。请核对网络、设备 IP 和 Wi-Fi 接收固件。");
            }
        }
        catch (FormatException) { return Result(false, "画面编码无效。"); }
        catch (IOException) { return Result(false, "传输中断，请重新发送。"); }
    }

    private static bool IsLocalNetwork(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 192 && b[1] == 168) ||
            (b[0] == 172 && b[1] >= 16 && b[1] <= 31));
    }

    private static string Result(bool ok, string message)
    {
        return new JavaScriptSerializer().Serialize(new { type = "screen", ok, message });
    }
}
