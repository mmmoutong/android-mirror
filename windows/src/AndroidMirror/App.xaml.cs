using System.Diagnostics;
using AndroidMirror.Device;
using AndroidMirror.Features;
using AndroidMirror.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AndroidMirror;

public partial class App : Application
{
    public static App? Instance { get; private set; }

    private MainWindow? _window;
    private TrayIcon? _tray;
    private DispatcherQueue? _dispatcher;

    public App()
    {
        Instance = this;
        InitializeComponent();
        UnhandledException += (_, e) => Debug.WriteLine($"[app] 未处理的异常：{e.Exception}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        PhoneNotifications.Initialize(ShowMirrorFromAnyThread);

        _window = new MainWindow();
        _tray = new TrayIcon(this);

        var monitor = DeviceMonitor.Shared;
        monitor.Changed += (list, error) =>
        {
            Companion.SetupIfNeeded(list);
            _window?.DevicesChanged(list, error);
        };
        var bridge = NotificationBridge.Shared;
        bridge.Posted += n => _dispatcher.TryEnqueue(() =>
        {
            if (AppSettings.Current.ShowNotifications && _window?.IsMirrorForeground != true)
                PhoneNotifications.Show(n);
        });
        bridge.Removed += key => _dispatcher.TryEnqueue(() => PhoneNotifications.Remove(key));
        bridge.Start();
        monitor.Start();

        _window.OpenMirror();
    }

    public MainWindow? Window => _window;

    /// <summary>从托盘、通知或第二个实例打开镜像窗口（任意线程）。</summary>
    public void ShowMirrorFromAnyThread()
    {
        _dispatcher?.TryEnqueue(() => _window?.OpenMirror());
    }

    /// <summary>真正退出：断开、清理托盘和通知注册。</summary>
    public void Quit()
    {
        _window?.Shutdown();
        DeviceMonitor.Shared.Stop();
        NotificationBridge.Shared.Stop();
        _tray?.Dispose();
        PhoneNotifications.Unregister();
        Exit();
    }
}
