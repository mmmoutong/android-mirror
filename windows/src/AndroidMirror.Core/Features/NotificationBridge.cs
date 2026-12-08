using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AndroidMirror.Session;

namespace AndroidMirror.Features;

/// <summary>
/// 接收手机伴生 App（Mirror 助手）转发的通知。
/// 手机经 <c>adb reverse tcp:27200 tcp:27200</c> 连到本机 127.0.0.1:27200，每行一个 JSON（与 Mac 版同一协议）。
/// 事件在后台线程触发，显示交给界面层。
/// </summary>
public sealed class NotificationBridge
{
    public static NotificationBridge Shared { get; } = new();
    public const int Port = 27200;

    public sealed record PhoneNotification(string Key, string Package, string App, string Title, string Text);

    public event Action<PhoneNotification>? Posted;
    public event Action<string>? Removed;
    public event Action<string>? CompanionConnected;

    private LocalListener? _listener;
    private readonly List<Connection> _connections = [];
    private readonly object _gate = new();
    private bool _mirroring;

    public void Start()
    {
        try
        {
            var listener = new LocalListener(Port, Port);
            _listener = listener;
            new Thread(() => AcceptLoop(listener)) { IsBackground = true, Name = "notification accept" }.Start();
        }
        catch (Exception e)
        {
            Debug.WriteLine($"[notify] 无法监听 {Port}：{e.Message}");
        }
    }

    public void Stop() => _listener?.Close();

    /// <summary>告诉手机当前是否在镜像（手机端据此持有 WifiLock，防止锁屏断流）</summary>
    public void SetMirroring(bool active)
    {
        Connection[] connections;
        lock (_gate)
        {
            _mirroring = active;
            connections = [.. _connections];
        }
        foreach (var c in connections) Send(new JsonObject { ["type"] = "mirroring", ["active"] = active }, c);
    }

    private void AcceptLoop(LocalListener listener)
    {
        while (true)
        {
            Connection c;
            try { c = listener.Accept(TimeSpan.FromHours(1)); }
            catch (TimeoutException) { continue; }
            catch { return; }

            bool active;
            lock (_gate)
            {
                _connections.Add(c);
                active = _mirroring;
            }
            Send(new JsonObject { ["type"] = "mirroring", ["active"] = active }, c);
            new Thread(() => ReadLoop(c)) { IsBackground = true, Name = "notification read" }.Start();
        }
    }

    private void ReadLoop(Connection c)
    {
        var buffer = new List<byte>();
        try
        {
            while (c.ReadSome() is { } chunk)
            {
                buffer.AddRange(chunk);
                int nl;
                while ((nl = buffer.IndexOf((byte)'\n')) >= 0)
                {
                    var line = Encoding.UTF8.GetString(buffer.GetRange(0, nl).ToArray());
                    buffer.RemoveRange(0, nl + 1);
                    try
                    {
                        if (JsonNode.Parse(line) is JsonObject obj) Handle(obj);
                    }
                    catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
                    {
                        // 格式不对的行直接忽略
                    }
                }
            }
        }
        finally
        {
            lock (_gate) _connections.Remove(c);
            c.Close();
        }
    }

    private static void Send(JsonObject obj, Connection c)
    {
        try { c.Write(Encoding.UTF8.GetBytes(obj.ToJsonString() + "\n")); } catch { }
    }

    private void Handle(JsonObject msg)
    {
        string S(string key) => msg[key]?.GetValue<string>() ?? "";
        switch (S("type"))
        {
            case "hello":
                Debug.WriteLine($"[notify] 伴生 App 已连接，版本 {msg["version"]}");
                CompanionConnected?.Invoke(msg["version"]?.ToString() ?? "?");
                break;
            case "notification":
                if (S("key") is { Length: > 0 } key)
                    Posted?.Invoke(new PhoneNotification(key, S("pkg"), S("app"), S("title"), S("text")));
                break;
            case "notificationRemoved":
                if (S("key") is { Length: > 0 } removed) Removed?.Invoke(removed);
                break;
        }
    }
}
