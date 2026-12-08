using QRCoder;

namespace AndroidMirror.Device;

/// <summary><c>adb mdns services</c> 的解析与辅助连接。</summary>
public static class Mdns
{
    public sealed record Service(string Name, string Type, string Address);

    public static IReadOnlyList<Service> Services()
    {
        var output = Adb.Check(["mdns", "services"], timeoutMs: 5_000);
        var list = new List<Service>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            // 名字里可能含空格：类型字段以 _adb 开头，地址是它后面那一项
            var typeIndex = Array.FindIndex(parts, p => p.StartsWith("_adb"));
            if (typeIndex < 1 || typeIndex + 1 >= parts.Length) continue;
            list.Add(new Service(string.Join(' ', parts[..typeIndex]), parts[typeIndex].Trim('.'), parts[typeIndex + 1]));
        }
        return list;
    }

    /// <summary>
    /// 对发现的 <c>_adb-tls-connect._tcp</c> 服务执行 adb connect（未配对的设备会被拒绝，没有副作用）。
    /// host 为空时尝试所有。
    /// </summary>
    public static void ConnectServices(string host = "")
    {
        IReadOnlyList<Service> list;
        try { list = Services(); } catch { return; }
        foreach (var s in list.Where(s => s.Type == "_adb-tls-connect._tcp"
                                          && (host.Length == 0 || s.Address.StartsWith(host + ":"))))
        {
            try { Adb.Run(["connect", s.Address], timeoutMs: 8_000); } catch { }
        }
    }
}

/// <summary>
/// 首次无线配对：电脑显示二维码 → 手机「无线调试 → 使用二维码配对设备」扫描
/// → 手机以二维码里的名字广播 <c>_adb-tls-pairing._tcp</c> → 发现后执行 <c>adb pair</c>。
/// 事件在调用 <see cref="Start"/> 的线程上触发。
/// </summary>
public sealed class Pairing
{
    public string ServiceName { get; }
    public string Password { get; }
    public event Action<string>? Paired;
    public event Action<string>? Failed;

    private Timer? _timer;
    private SynchronizationContext? _context;
    private int _busy;

    public Pairing()
    {
        const string chars = "abcdefghjkmnpqrstuvwxyz23456789";
        string Random(int n) => new(Enumerable.Range(0, n).Select(_ => chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
        ServiceName = "AndroidMirror-" + Random(6);
        Password = Random(10);
    }

    /// <summary>与 Android Studio 相同的格式</summary>
    public string QrPayload => $"WIFI:T:ADB;S:{ServiceName};P:{Password};;";

    /// <summary>二维码 PNG（黑码白底，每个码点 pixelsPerModule 像素）。</summary>
    public byte[] QrPng(int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(QrPayload, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule, drawQuietZones: false);
    }

    public void Start()
    {
        _context = SynchronizationContext.Current;
        _timer = new Timer(_ => Poll(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1.5));
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            IReadOnlyList<Mdns.Service> services;
            try { services = Mdns.Services(); } catch { return; }
            var target = services.FirstOrDefault(s => s.Name == ServiceName && s.Type == "_adb-tls-pairing._tcp");
            if (target == null) return;
            try
            {
                Pair(target.Address, Password);
                Stop();
                Post(() => Paired?.Invoke(target.Address));
            }
            catch (Exception e)
            {
                Post(() => Failed?.Invoke(e.Message));
            }
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void Post(Action a)
    {
        if (_context != null) _context.Post(_ => a(), null); else a();
    }

    /// <summary>配对码配对：<c>adb pair &lt;ip:port&gt; &lt;code&gt;</c>（在后台线程调用）。成功后立即尝试连接。</summary>
    public static void Pair(string address, string code)
    {
        var output = Adb.Check(["pair", address, code], timeoutMs: 20_000);
        if (!output.Contains("Successfully paired"))
            throw new AdbException(output.Trim());
        var host = address.Split(':')[0];
        Mdns.ConnectServices(host);
    }

    /// <summary>局域网里正在等待配对码的手机地址（用于自动填写）。</summary>
    public static string? FindPairingAddress()
    {
        try { return Mdns.Services().FirstOrDefault(s => s.Type == "_adb-tls-pairing._tcp")?.Address; }
        catch { return null; }
    }
}
