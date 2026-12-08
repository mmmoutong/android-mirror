namespace AndroidMirror.Device;

/// <summary>设置页「设备」一节显示的信息。</summary>
public sealed record DeviceInfo(string Name, string Android, string Connection, string Companion)
{
    /// <summary>读取当前设备信息（后台线程调用，几次 adb shell）。</summary>
    public static DeviceInfo? Load()
    {
        var device = DeviceMonitor.Pick(DeviceMonitor.Shared.Devices);
        if (device == null) return null;
        var s = device.Serial;

        string Try(string command, string fallback)
        {
            try { return Adb.Shell(command, s); } catch { return fallback; }
        }

        var model = Try("getprop ro.product.model", device.Model ?? s);
        var release = Try("getprop ro.build.version.release", "?");
        string connection;
        if (device.IsWireless)
        {
            // 「3: wlan0    inet 192.168.1.23/24 brd ...」
            var line = Try("ip -4 -o addr show wlan0", "");
            var ip = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                         .FirstOrDefault(p => p.Contains('/'))?.Split('/')[0];
            connection = ip != null ? $"无线（{ip}）" : "无线";
        }
        else
        {
            connection = "USB";
        }
        var version = AndroidMirror.Device.Companion.InstalledVersionName(s);
        return new DeviceInfo(model.Replace('_', ' '), $"Android {release}", connection,
            version != null ? $"已安装 {version}" : "未安装");
    }
}
