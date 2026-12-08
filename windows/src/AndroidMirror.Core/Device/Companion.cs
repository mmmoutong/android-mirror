using System.Diagnostics;
using System.Text.RegularExpressions;
using AndroidMirror.Features;

namespace AndroidMirror.Device;

/// <summary>
/// 手机伴生 App（Mirror 助手）：自动安装/更新、授权、建立通知通道。
/// 每次有设备连上时执行一次，全部操作都是幂等的。
/// 安装包与 Mac 版共用（android-companion/dist/companion.apk），由 build.ps1 复制到 App 目录。
/// </summary>
public static partial class Companion
{
    public const string Package = "local.androidmirror.companion";
    private static readonly HashSet<string> Configured = [];
    private static readonly object Gate = new();

    public static string? ApkPath
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "companion.apk");
            return File.Exists(path) ? path : null;
        }
    }

    public static int? BundledVersion
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "companion.version");
            return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var v) ? v : null;
        }
    }

    /// <summary>对新出现的设备做一次配置（后台执行）。</summary>
    public static void SetupIfNeeded(IReadOnlyList<AdbDevice> devices)
    {
        lock (Gate)
        {
            foreach (var d in devices.Where(d => d.IsReady && !Configured.Contains(d.Serial)))
            {
                Configured.Add(d.Serial);
                var serial = d.Serial;
                ThreadPool.QueueUserWorkItem(_ => Setup(serial));
            }
            // 断开的设备下次连上时重新配置（adb reverse 会随连接消失）
            Configured.RemoveWhere(s => !devices.Any(d => d.Serial == s && d.IsReady));
        }
    }

    public static int? InstalledVersion(string serial)
    {
        try
        {
            var output = Adb.Shell($"dumpsys package {Package} | grep versionCode", serial);
            var m = VersionCode().Match(output);
            return m.Success ? int.Parse(m.Groups[1].Value) : null;
        }
        catch { return null; }
    }

    public static string? InstalledVersionName(string serial)
    {
        try
        {
            var output = Adb.Shell($"dumpsys package {Package} | grep versionName", serial);
            var i = output.IndexOf("versionName=", StringComparison.Ordinal);
            return i < 0 ? null : output[(i + "versionName=".Length)..].Split('\n')[0].Trim();
        }
        catch { return null; }
    }

    [GeneratedRegex(@"versionCode=(\d+)")]
    private static partial Regex VersionCode();

    private static void Setup(string serial)
    {
        var apk = ApkPath;
        if (apk == null)
        {
            Debug.WriteLine("[companion] 没有打包伴生 App，跳过");
            return;
        }
        var installed = InstalledVersion(serial);
        var bundled = BundledVersion ?? int.MaxValue;
        if (installed == null || installed < bundled)
        {
            Debug.WriteLine($"[companion] 安装伴生 App（已装 {installed?.ToString() ?? "无"}，新版 {bundled}）");
            try { Adb.Check(["install", "-r", apk], serial, 120_000); }
            catch (Exception e)
            {
                Debug.WriteLine($"[companion] 安装失败：{e.Message}");
                return;
            }
        }
        var p = Package;
        string[] commands =
        [
            $"pm grant {p} android.permission.WRITE_SECURE_SETTINGS",
            $"pm grant {p} android.permission.POST_NOTIFICATIONS",
            $"cmd notification allow_listener {p}/{p}.NotificationForwarder",
            $"dumpsys deviceidle whitelist +{p}",
            $"am broadcast -n {p}/.BootReceiver", // 服务不对外导出，借开机广播接收器启动
        ];
        foreach (var c in commands)
        {
            try
            {
                var r = Adb.Run(["shell", c], serial, 15_000);
                if (!r.Ok) Debug.WriteLine($"[companion] {c} 失败：{r.Stderr}");
            }
            catch { }
        }
        try
        {
            var port = NotificationBridge.Port.ToString();
            Adb.Check(["reverse", $"tcp:{port}", $"tcp:{port}"], serial);
            Debug.WriteLine($"[companion] 通知通道已建立 {serial}");
        }
        catch (Exception e)
        {
            Debug.WriteLine($"[companion] adb reverse 失败：{e.Message}");
        }
    }
}
