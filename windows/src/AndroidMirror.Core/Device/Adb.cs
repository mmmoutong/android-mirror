using System.Diagnostics;
using System.Text;

namespace AndroidMirror.Device;

public sealed record AdbDevice(string Serial, string State, string? Model)
{
    /// <summary>无线连接：<c>ip:port</c> 或 mDNS 名（<c>adb-xxx._adb-tls-connect._tcp</c>）</summary>
    public bool IsWireless => Serial.Contains(':') || Serial.Contains("._adb-tls-connect.");
    public bool IsReady => State == "device";
    public string DisplayName => (Model ?? Serial).Replace('_', ' ');
}

public readonly record struct AdbResult(int Status, string Stdout, string Stderr)
{
    public bool Ok => Status == 0;
}

public class AdbException(string message) : Exception(message);

public sealed class AdbNotFoundException()
    : AdbException("没有找到 adb.exe。请重新运行 scripts\\build.ps1 打包，或安装 Android 平台工具并加入 PATH。");

/// <summary>adb 命令行的轻量封装。优先使用 App 目录里打包的 adb.exe。</summary>
public static class Adb
{
    public static readonly string? Executable = Locate();

    private static string? Locate()
    {
        var candidates = new List<string?>
        {
            Environment.GetEnvironmentVariable("ADB"),
            Path.Combine(AppContext.BaseDirectory, "adb", "adb.exe"),
        };
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(local))
            candidates.Add(Path.Combine(local, "Android", "Sdk", "platform-tools", "adb.exe"));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0) candidates.Add(Path.Combine(dir, "adb.exe"));
        return candidates.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }

    private static ProcessStartInfo StartInfo(string exe, IEnumerable<string> args, string? serial)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (serial != null)
        {
            info.ArgumentList.Add("-s");
            info.ArgumentList.Add(serial);
        }
        foreach (var a in args) info.ArgumentList.Add(a);
        return info;
    }

    /// <summary>同步执行一条 adb 命令（在后台线程调用）。</summary>
    public static AdbResult Run(IReadOnlyList<string> args, string? serial = null, int timeoutMs = 30_000)
    {
        var exe = Executable ?? throw new AdbNotFoundException();
        using var p = new Process { StartInfo = StartInfo(exe, args, serial) };
        p.Start();
        // 两个管道并行读，避免输出过多时阻塞子进程
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            throw new AdbException($"adb {string.Join(' ', args)} 超时");
        }
        p.WaitForExit();
        return new AdbResult(p.ExitCode, stdout.Result, stderr.Result);
    }

    /// <summary>执行并在失败时抛错，返回标准输出。</summary>
    public static string Check(IReadOnlyList<string> args, string? serial = null, int timeoutMs = 30_000)
    {
        var r = Run(args, serial, timeoutMs);
        if (!r.Ok)
        {
            var msg = (r.Stderr + r.Stdout).Trim();
            throw new AdbException($"adb {args.FirstOrDefault()} 失败：{msg}");
        }
        return r.Stdout;
    }

    /// <summary>启动一个长期运行的 adb 进程（例如在手机上运行 scrcpy-server）。</summary>
    public static Process Launch(IReadOnlyList<string> args, string? serial, Action<string> onOutput, Action<int> onExit)
    {
        var exe = Executable ?? throw new AdbNotFoundException();
        var p = new Process { StartInfo = StartInfo(exe, args, serial), EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
        p.Exited += (_, _) =>
        {
            int code;
            try { code = p.ExitCode; } catch { code = -1; }
            onExit(code);
        };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    public static IReadOnlyList<AdbDevice> Devices() => ParseDevices(Check(["devices", "-l"], timeoutMs: 10_000));

    /// <summary>解析 <c>adb devices -l</c> 的输出。</summary>
    internal static IReadOnlyList<AdbDevice> ParseDevices(string output)
    {
        var list = new List<AdbDevice>();
        foreach (var raw in output.Split('\n').Skip(1))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('*')) continue;
            // mDNS 名里可能有空格，例如「adb-xxx (2)._adb-tls-connect._tcp」，用状态字段定位
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var stateIndex = Array.FindIndex(parts, s => s is "device" or "offline" or "unauthorized" or "authorizing"
                                                              or "connecting" or "recovery" or "sideload" or "bootloader");
            if (stateIndex < 1) continue;
            var serial = string.Join(' ', parts[..stateIndex]);
            var model = parts.FirstOrDefault(s => s.StartsWith("model:"))?["model:".Length..];
            list.Add(new AdbDevice(serial, parts[stateIndex], model));
        }
        return list;
    }

    public static string Shell(string command, string serial, int timeoutMs = 15_000) =>
        Check(["shell", command], serial, timeoutMs).Trim();
}
