using System.Text.RegularExpressions;
using AndroidMirror.Settings;

namespace AndroidMirror.Device;

/// <summary>
/// 每 2 秒查询一次 adb 设备列表。已配对的无线设备由 adb 自带的 mDNS 自动连接；
/// 没有可用设备时，每隔几秒主动连接一次局域网里的无线调试服务。
/// 事件在调用 <see cref="Start"/> 的线程（界面线程）上触发。
/// </summary>
public sealed partial class DeviceMonitor
{
    public static DeviceMonitor Shared { get; } = new();

    public event Action<IReadOnlyList<AdbDevice>, Exception?>? Changed;
    public IReadOnlyList<AdbDevice> Devices { get; private set; } = [];

    private Timer? _timer;
    private SynchronizationContext? _context;
    private string? _lastError;
    private int _idlePolls;
    private int _polling;

    public void Start()
    {
        _context = SynchronizationContext.Current;
        ThreadPool.QueueUserWorkItem(_ => { try { Adb.Run(["start-server"], timeoutMs: 20_000); } catch { } });
        _timer = new Timer(_ => Poll(), null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1) return; // 上一轮还没结束
        try
        {
            var list = Deduplicate(Adb.Devices());
            if (!list.Any(d => d.IsReady))
            {
                _idlePolls++;
                if (_idlePolls % 3 == 1)
                {
                    Mdns.ConnectServices();
                    list = Deduplicate(Adb.Devices());
                }
            }
            else
            {
                _idlePolls = 0;
            }
            if (!list.SequenceEqual(Devices) || _lastError != null)
            {
                Devices = list;
                _lastError = null;
                Post(() => Changed?.Invoke(list, null));
            }
        }
        catch (Exception e)
        {
            if (e.Message != _lastError)
            {
                _lastError = e.Message;
                Devices = [];
                Post(() => Changed?.Invoke([], e));
            }
        }
        finally
        {
            Interlocked.Exchange(ref _polling, 0);
        }
    }

    private void Post(Action action)
    {
        if (_context != null) _context.Post(_ => action(), null);
        else action();
    }

    /// <summary>
    /// 同一台手机有时会以两个 mDNS 名出现（「adb-xxx._adb-tls-connect._tcp」和「adb-xxx (2)._adb-tls-connect._tcp」），
    /// 合并成一个，优先保留可用的那条。
    /// </summary>
    internal static IReadOnlyList<AdbDevice> Deduplicate(IEnumerable<AdbDevice> devices) =>
        devices.GroupBy(d => DuplicateSuffix().Replace(d.Serial, ""))
               .Select(g => g.OrderByDescending(d => d.IsReady).ThenBy(d => d.Serial.Length).First())
               .ToList();

    [GeneratedRegex(@" \(\d+\)(?=\._adb-tls-connect\.)")]
    private static partial Regex DuplicateSuffix();

    /// <summary>选择要连接的设备：优先上次用过的，其次无线设备。</summary>
    public static AdbDevice? Pick(IReadOnlyList<AdbDevice> list)
    {
        var ready = list.Where(d => d.IsReady).ToList();
        var last = AppSettings.Current.LastSerial;
        if (last != null && ready.FirstOrDefault(d => d.Serial == last) is { } d0) return d0;
        return ready.FirstOrDefault(d => d.IsWireless) ?? ready.FirstOrDefault();
    }
}
