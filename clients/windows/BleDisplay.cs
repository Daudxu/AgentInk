using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

internal sealed class BleDisplay
{
    private static readonly Guid Service = new Guid("47b10000-1711-4aa0-aabb-001122334455");
    private static readonly Guid Characteristic = new Guid("47b10001-1711-4aa0-aabb-001122334455");
    private readonly SemaphoreSlim gate = new SemaphoreSlim(1);
    private readonly string saved = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EInkMonitorManager", "ble-device.txt");
    private BluetoothLEDevice device;
    private GattDeviceService service;
    private GattCharacteristic channel;

    private static async Task<T> Wait<T>(IAsyncOperation<T> operation, int timeoutMs = 12000)
    {
        var done = new TaskCompletionSource<T>();
        operation.Completed = (op, status) => {
            try { done.TrySetResult(op.GetResults()); }
            catch (Exception ex) { done.TrySetException(ex); }
        };
        if (await Task.WhenAny(done.Task, Task.Delay(timeoutMs)) != done.Task)
        {
            try { operation.Cancel(); } catch {}
            throw new IOException("蓝牙操作超时，请确认墨水屏已开机并重试。");
        }
        return await done.Task;
    }

    internal bool Connected { get { return channel != null && device != null && device.ConnectionStatus == BluetoothConnectionStatus.Connected; } }

    private void Close()
    {
        channel = null;
        if (service != null) service.Dispose();
        service = null;
        if (device != null) device.Dispose();
        device = null;
    }

    private async Task Open(string id, bool pair)
    {
        Close();
        device = await Wait(BluetoothLEDevice.FromBluetoothAddressAsync(Convert.ToUInt64(id, 16)));
        if (device == null) throw new IOException("找不到设备，请重新扫描。");
        var services = await Wait(device.GetGattServicesAsync());
        if (services.Status != GattCommunicationStatus.Success)
            services = await Wait(device.GetGattServicesAsync(BluetoothCacheMode.Uncached));
        if (services.Status != GattCommunicationStatus.Success)
            throw new IOException("找不到墨水屏 GATT 服务（" + services.Status + "）。");
        service = null;
        foreach (var s in services.Services)
            if (s.Uuid == Service) { service = s; break; }
        if (service == null)
            throw new IOException("未找到墨水屏 GATT 服务。");
        var chars = await Wait(service.GetCharacteristicsAsync());
        if (chars.Status != GattCommunicationStatus.Success)
            chars = await Wait(service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached));
        if (chars.Status != GattCommunicationStatus.Success)
            throw new IOException("找不到墨水屏传输特征（" + chars.Status + "）。");
        channel = null;
        foreach (var ch in chars.Characteristics)
            if (ch.Uuid == Characteristic) { channel = ch; break; }
        if (channel == null)
            throw new IOException("未找到墨水屏传输特征。");
        await ReadStatus();
    }

    internal async Task Pair(string id)
    {
        await gate.WaitAsync();
        try
        {
            await Open(id, true);
            Directory.CreateDirectory(Path.GetDirectoryName(saved));
            File.WriteAllText(saved, id);
        }
        catch { Close(); throw; }
        finally { gate.Release(); }
    }

    internal async Task<bool> Restore()
    {
        if (!File.Exists(saved)) return false;
        await gate.WaitAsync();
        try {
            if (!Connected) await Open(File.ReadAllText(saved), false);
            return Connected;
        } catch { Close(); return false; }
        finally { gate.Release(); }
    }

    internal async Task Reset()
    {
        await gate.WaitAsync();
        try
        {
            Close();
            if (File.Exists(saved)) File.Delete(saved);
        }
        finally { gate.Release(); }
    }

    private async Task Write(byte[] packet)
    {
        using (var writer = new DataWriter()) {
            writer.WriteBytes(packet);
            var result = await Wait(channel.WriteValueAsync(writer.DetachBuffer(), GattWriteOption.WriteWithResponse));
            if (result != GattCommunicationStatus.Success) throw new IOException("蓝牙写入失败：" + result);
        }
    }

    private async Task<byte> ReadStatus()
    {
        var result = await Wait(channel.ReadValueAsync(BluetoothCacheMode.Uncached));
        if (result.Status != GattCommunicationStatus.Success || result.Value.Length != 1)
            throw new IOException("读取屏幕状态失败（" + result.Status + "）。");
        using (var reader = DataReader.FromBuffer(result.Value)) return reader.ReadByte();
    }

    internal async Task Send(string encoded, Action<int> onProgress = null)
    {
        byte[] frame = Convert.FromBase64String(encoded);
        if (frame.Length != 30000) throw new IOException("帧长度错误。");
        await gate.WaitAsync();
        try
        {
            if (!Connected)
            {
                if (!File.Exists(saved)) throw new IOException("请先连接墨水屏。");
                await Open(File.ReadAllText(saved), false);
            }
            if (await ReadStatus() == 3) throw new IOException("墨水屏正在刷新，请稍后重试。");
            await Write(new byte[] { 1 });
            if (await ReadStatus() != 0) throw new IOException("设备未接受新画面。");
            int chunk = 180;
            try { chunk = Math.Min(240, Math.Max(19, service.Session.MaxPduSize - 4)); } catch {}
            int lastPct = -1;
            for (int offset = 0; offset < frame.Length; offset += chunk)
            {
                int count = Math.Min(chunk, frame.Length - offset);
                byte[] packet = new byte[count + 1];
                packet[0] = 2;
                System.Buffer.BlockCopy(frame, offset, packet, 1, count);
                await Write(packet);
                int pct = Math.Min(95, (int)Math.Round(90.0 * (offset + count) / frame.Length));
                if (onProgress != null && pct - lastPct >= 10)
                {
                    lastPct = pct;
                    onProgress(pct);
                }
            }
            if (onProgress != null) onProgress(95);
            await Write(new byte[] { 3 });
            for (int poll = 0; poll < 360; poll++)
            {
                byte status = await ReadStatus();
                if (status == 1) { if (onProgress != null) onProgress(100); return; }
                if (status == 2) throw new IOException("设备拒绝画面。");
                await Task.Delay(250);
            }
            throw new IOException("等待墨水屏确认超时。");
        }
        catch { Close(); throw; }
        finally { gate.Release(); }
    }
}
