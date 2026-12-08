using System.Diagnostics;
using AndroidMirror.Device;
using AndroidMirror.Protocol;
using AndroidMirror.Settings;

namespace AndroidMirror.Session;

/// <summary>
/// 一次镜像会话：推送并启动手机端 scrcpy-server，建立 video + control 两条连接。
/// 回调都在后台线程触发，界面层自己切回界面线程。
/// </summary>
public sealed class ScrcpySession
{
    /// <summary>必须与打包的 scrcpy-server 版本完全一致（scrcpy 协议没有兼容性保证）。</summary>
    public const string ServerVersion = "5.0.1";
    public const string DevicePath = "/data/local/tmp/scrcpy-server.jar";

    public sealed class Config
    {
        public MirrorMode Mode { get; init; }
        public VideoCodec Codec { get; init; } = VideoCodec.H265;
        public int BitRate { get; init; } = 16_000_000;
        public int MaxFps { get; init; } = 60;
        /// <summary>视频最长边上限（0 = 不限制）</summary>
        public int MaxSize { get; init; }
        /// <summary>虚拟屏初始像素尺寸（锁屏模式、大屏模式）</summary>
        public int DisplayWidth { get; init; } = 1080;
        public int DisplayHeight { get; init; } = 1440;
        public int Dpi { get; init; } = 320;
        /// <summary>连接后在虚拟屏上打开的 App（包名，空则不打开）</summary>
        public string StartApp { get; init; } = "";
        /// <summary>local / fallback / hide；null 表示用 scrcpy 默认</summary>
        public string? ImePolicy { get; init; } = "hide";
    }

    public string Serial { get; }
    public Config Settings { get; }

    public event Action<string>? Status;
    public event Action<string, VideoCodec>? Connected;
    /// <summary>新的采集会话：宽、高、是否由本端请求的缩放导致</summary>
    public event Action<int, int, bool>? VideoSessionStarted;
    public event Action<VideoEvent.Packet>? VideoPacket;
    public event Action<DeviceMessage>? DeviceMessageReceived;
    /// <summary>会话结束；参数为错误，用户主动停止时为 null</summary>
    public event Action<Exception?>? Ended;

    private LocalListener? _listener;
    private Connection? _video;
    private Connection? _control;
    private Process? _server;
    private readonly object _gate = new();
    private readonly BlockingQueueWriter _writer;
    private bool _ended;
    private bool _stopping;

    public ScrcpySession(string serial, Config config)
    {
        Serial = serial;
        Settings = config;
        _writer = new BlockingQueueWriter(() => _control);
    }

    public static string? BundledServerPath
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "scrcpy-server");
            return File.Exists(path) ? path : null;
        }
    }

    public bool IsWireless => new AdbDevice(Serial, "", null).IsWireless;

    public void Start()
    {
        var t = new Thread(() =>
        {
            try { Connect(); }
            catch (Exception e) { Finish(e); }
        }) { IsBackground = true, Name = "scrcpy video" };
        t.Start();
    }

    public void Stop()
    {
        lock (_gate) _stopping = true;
        _video?.Close();
        _control?.Close();
        _listener?.Close();
        KillServer();
    }

    /// <summary>按顺序发送控制消息（不阻塞调用线程）。</summary>
    public void Send(ControlMessage message) => _writer.Enqueue(message.Serialize());

    private void Connect()
    {
        var server = BundledServerPath
                     ?? throw new AdbException("找不到 scrcpy-server，请重新运行 scripts\\build.ps1 打包");
        Status?.Invoke("正在推送服务端…");
        Adb.Check(["push", server, DevicePath], Serial, 30_000);

        var scid = Random.Shared.Next(1, 0x7fff_ffff).ToString("x8");
        var listener = new LocalListener(27183, 27199);
        _listener = listener;
        var socketName = $"localabstract:scrcpy_{scid}";
        Adb.Check(["reverse", socketName, $"tcp:{listener.Port}"], Serial);
        var tunnelRemoved = false;
        void RemoveTunnel()
        {
            if (tunnelRemoved) return;
            tunnelRemoved = true;
            try { Adb.Run(["reverse", "--remove", socketName], Serial); } catch { }
        }

        Connection video, control;
        try
        {
            Status?.Invoke("正在启动手机端服务…");
            var args = new List<string>
            {
                "shell", $"CLASSPATH={DevicePath}", "app_process", "/", "com.genymobile.scrcpy.Server",
                ServerVersion,
                $"scid={scid}", "log_level=info",
                "audio=false",
                $"video_codec={Settings.Codec.ServerName()}",
                $"video_bit_rate={Settings.BitRate}",
                $"max_fps={Settings.MaxFps}",
            };
            if (Settings.MaxSize > 0) args.Add($"max_size={Settings.MaxSize}");
            if (Settings.Mode.UsesVirtualDisplay())
            {
                args.Add($"new_display={Settings.DisplayWidth}x{Settings.DisplayHeight}/{Settings.Dpi}");
                args.Add("flex_display=true");
                args.Add("keep_active=true");
                if (Settings.ImePolicy != null) args.Add($"display_ime_policy={Settings.ImePolicy}");
            }

            _server = Adb.Launch(args, Serial,
                line => Debug.WriteLine($"[server] {line}"),
                status =>
                {
                    Debug.WriteLine($"[server] 进程退出 {status}");
                    Finish(status == 0 ? null : new AdbException($"手机端服务异常退出（{status}），可能是编码器不支持当前设置"));
                });

            // 顺序：video → control（音频关闭）
            video = listener.Accept(TimeSpan.FromSeconds(15));
            _video = video;
            control = listener.Accept(TimeSpan.FromSeconds(5));
            _control = control;
            listener.Close();
        }
        finally
        {
            RemoveTunnel(); // 连接已建立（或失败），隧道不再需要
        }

        var reader = new VideoStreamReader(video);
        var name = reader.ReadDeviceName();
        var codec = reader.ReadCodec();
        Connected?.Invoke(name, codec);

        if (Settings.Mode.UsesVirtualDisplay() && Settings.StartApp.Length > 0)
            Send(new ControlMessage.StartApp(Settings.StartApp));

        new Thread(() =>
        {
            try
            {
                while (true) DeviceMessageReceived?.Invoke(DeviceMessage.Read(control));
            }
            catch (Exception e) { Finish(e); }
        }) { IsBackground = true, Name = "scrcpy control" }.Start();

        // 当前线程负责读视频
        while (true)
        {
            switch (reader.Next())
            {
                case VideoEvent.SessionStarted s:
                    VideoSessionStarted?.Invoke(s.Width, s.Height, s.ClientResized);
                    break;
                case VideoEvent.Packet p:
                    VideoPacket?.Invoke(p);
                    break;
            }
        }
    }

    private void KillServer()
    {
        try
        {
            if (_server is { HasExited: false }) _server.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private void Finish(Exception? error)
    {
        bool userStopped;
        lock (_gate)
        {
            if (_ended) return;
            _ended = true;
            userStopped = _stopping;
        }
        _video?.Close();
        _control?.Close();
        _listener?.Close();
        _writer.Stop();
        KillServer();
        Ended?.Invoke(userStopped ? null : error);
    }

    /// <summary>后台线程按顺序写控制消息。</summary>
    private sealed class BlockingQueueWriter
    {
        private readonly System.Collections.Concurrent.BlockingCollection<byte[]> _queue = new();
        private readonly Func<Connection?> _connection;

        public BlockingQueueWriter(Func<Connection?> connection)
        {
            _connection = connection;
            new Thread(Run) { IsBackground = true, Name = "scrcpy control writer" }.Start();
        }

        public void Enqueue(byte[] data)
        {
            if (!_queue.IsAddingCompleted)
            {
                try { _queue.Add(data); } catch (InvalidOperationException) { }
            }
        }

        public void Stop() => _queue.CompleteAdding();

        private void Run()
        {
            foreach (var data in _queue.GetConsumingEnumerable())
            {
                var c = _connection();
                if (c == null) continue; // 还没连上：丢弃（和 Mac 版一致）
                try { c.Write(data); } catch { /* 读线程会报告断开 */ }
            }
        }
    }
}
