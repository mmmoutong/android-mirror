using AndroidMirror.Device;
using AndroidMirror.Features;
using AndroidMirror.Input;
using AndroidMirror.Media;
using AndroidMirror.Protocol;
using AndroidMirror.Session;
using AndroidMirror.Settings;
using AndroidMirror.UI;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace AndroidMirror;

/// <summary>
/// 镜像窗口：管理连接、会话、模式和窗口尺寸（对应 Mac 版 MirrorWindowController）。
/// 关闭窗口 = 断开，虚拟屏和上面的 App 随之销毁；App 留在通知区域继续转发通知。
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>一次会话及其解码器（解码器在视频线程上创建）。</summary>
    private sealed class Live(ScrcpySession session)
    {
        public ScrcpySession Session { get; } = session;
        public volatile VideoDecoder? Decoder;
        public volatile bool ReceivedFrame;
    }

    private const double DefaultWidth = 420, DefaultHeight = 680, MinWidth = 340, MinHeight = 360;

    private readonly AppSettings _settings = AppSettings.Current;
    private readonly DispatcherQueue _dispatcher;
    private readonly MirrorInput _input;
    private readonly WindowSizing _sizing;
    private readonly VideoPresenter? _presenter;

    private MirrorMode _mode;
    private VideoCodec _codec;
    private volatile Live? _live;
    private ClipboardSync? _clipboard;
    private string? _deviceName;
    private bool _manuallyDisconnected;
    private bool _isActive;
    private bool _isWindowActivated;
    private bool _shuttingDown;
    private bool _syncingMode;
    private bool _settingsShown;
    private (int W, int H)? _lastRequestedSize;
    private (int W, int H) _videoSize;
    private OverlayPhase _phase = OverlayPhase.Connecting("正在查找手机…");
    private readonly DispatcherQueueTimer _retryTimer, _resizeTimer, _restartTimer, _toastTimer;

    public MainWindow()
    {
        InitializeComponent();
        _dispatcher = DispatcherQueue;
        _mode = _settings.Mode;
        _codec = _settings.VideoCodec;

        // 标题栏：内容延伸进标题栏，用 TitleBar 控件；系统按钮 48px 高
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AppWindow.Title = "Android Mirror";
        var scale = Win32.ScaleFor(this);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(MinWidth * scale);
            presenter.PreferredMinimumHeight = (int)(MinHeight * scale);
        }
        ApplyTheme();
        Root.ActualThemeChanged += (_, _) => UpdateCaptionButtons();
        RestoreBounds(scale);

        _retryTimer = NewTimer(() => ConnectIfPossible());
        _resizeTimer = NewTimer(SendDisplayResize);
        _restartTimer = NewTimer(() =>
        {
            if (!_isActive || _live == null) return;
            EndSession();
            ConnectIfPossible();
        });
        _toastTimer = NewTimer(() => Toast.IsOpen = false);

        // 视频：一个窗口一个 D3D 设备和交换链，跨会话复用
        try
        {
            _presenter = new VideoPresenter();
            Win32.SetSwapChain(VideoPanel, _presenter.CreateSwapChain(1, 1));
            VideoPanel.CompositionScaleChanged += (_, _) => UpdatePresenterSize();
        }
        catch (Exception e)
        {
            // 没有可用的 Direct3D 11 显卡驱动时无法显示画面
            _presenter = null;
            _phase = OverlayPhase.Error($"无法初始化视频渲染：{e.Message}", null);
        }

        // 完全镜像模式下拖动窗口保持画面比例（标题栏不参与比例）
        _sizing = new WindowSizing(Win32.Hwnd(this))
        {
            VideoAspect = () => _mode == MirrorMode.Mirror && _videoSize.W > 0 && !IsFullScreen
                ? (double)_videoSize.W / _videoSize.H
                : null,
            ChromeHeight = () => (int)Math.Round(AppTitleBar.ActualHeight * RasterScale),
        };

        _input = new MirrorInput(InputLayer, InputSink, () => _videoSize, ContentRect);
        _input.Send += m => { if (_live is { ReceivedFrame: true } l) l.Session.Send(m); };
        _input.TextInput += OnTextInput;
        _input.PasteRequested += () => { if (_live?.ReceivedFrame == true) _clipboard?.PasteComputerClipboard(); };
        _input.FilesDropped += OnFilesDropped;
        _input.PointerActivity += () => NavBar.PointerActivity();
        _input.PointerLeft += () => NavBar.Dismiss();
        _input.Typed += () => NavBar.Dismiss();

        // 点完悬浮条上的按钮，键盘焦点回到画面，继续打字
        NavBar.BackClicked += () => { PressKey(AKey.Back); _input.Focus(); };
        NavBar.HomeClicked += () => { PressKey(AKey.Home); _input.Focus(); };
        NavBar.RecentsClicked += () => { PressKey(AKey.AppSwitch); _input.Focus(); };

        Overlay.RetryClicked += () =>
        {
            _retryTimer.Stop();
            ConnectIfPossible();
        };
        Overlay.ReconnectClicked += Reconnect;

        AddAccelerators();
        AppWindow.Closing += OnClosing;
        Activated += (_, e) =>
        {
            _isWindowActivated = e.WindowActivationState != WindowActivationState.Deactivated;
            if (_isWindowActivated && !_settingsShown) _input.Focus();
        };
        AppSettings.DisplaySettingsChanged += () => _dispatcher.TryEnqueue(ScheduleRestart);

        SelectModeItem(_mode);
        SetPhase(_phase);
    }

    private DispatcherQueueTimer NewTimer(Action tick)
    {
        var t = _dispatcher.CreateTimer();
        t.IsRepeating = false;
        t.Tick += (_, _) => tick();
        return t;
    }

    private double RasterScale => Content?.XamlRoot?.RasterizationScale ?? Win32.ScaleFor(this);
    private bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    /// <summary>镜像窗口在前台（在前台时不弹通知横幅，手机画面上本来就看得到）</summary>
    public bool IsMirrorForeground => _isWindowActivated && AppWindow.IsVisible && !_settingsShown;

    // MARK: - 打开 / 关闭

    public void OpenMirror()
    {
        var wasActive = _isActive;
        _isActive = true;
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        if (wasActive) return;
        _manuallyDisconnected = false;
        SelectModeItem(_mode);
        ApplyModeToWindow();
        ConnectIfPossible();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveBounds();
        _isActive = false;
        EndSession();
        if (_shuttingDown) return;
        args.Cancel = true;
        ShowSettings(false);
        if (_settings.KeepInTray)
        {
            SetPhase(OverlayPhase.Connecting("正在查找手机…"));
            sender.Hide();
        }
        else
        {
            // 不在 Closing 事件里直接关窗口，排到下一轮再退出
            _dispatcher.TryEnqueue(() => App.Instance?.Quit());
        }
    }

    /// <summary>退出 App 前调用。</summary>
    public void Shutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        SaveBounds();
        _isActive = false;
        EndSession();
        Overlay.SetPhase(OverlayPhase.Hidden); // 停止配对轮询
        Close();
        _presenter?.Dispose();
    }

    /// <summary>手动断开：结束会话，不自动重连</summary>
    public void Disconnect()
    {
        if (!_isActive) return;
        _manuallyDisconnected = true;
        EndSession();
        SetPhase(OverlayPhase.Disconnected);
    }

    private void Reconnect()
    {
        _manuallyDisconnected = false;
        ConnectIfPossible();
    }

    // MARK: - 设备 / 会话

    public void DevicesChanged(IReadOnlyList<AdbDevice> list, Exception? error)
    {
        if (!_isActive || _live != null) return;
        ConnectIfPossible(list, error);
    }

    private void ConnectIfPossible(IReadOnlyList<AdbDevice>? list = null, Exception? error = null)
    {
        if (!_isActive || _live != null || _manuallyDisconnected || _presenter == null) return;
        if (error != null)
        {
            SetPhase(error is AdbNotFoundException ? OverlayPhase.AdbMissing : OverlayPhase.Error(error.Message, null));
            return;
        }
        var devices = list ?? DeviceMonitor.Shared.Devices;
        var device = DeviceMonitor.Pick(devices);
        if (device == null)
        {
            SetPhase(devices.Any(d => d.State == "unauthorized") ? OverlayPhase.WaitingAuthorization : OverlayPhase.Pairing);
            return;
        }
        StartSession(device.Serial, device.Model);
    }

    private void ScheduleRestart()
    {
        _codec = _settings.VideoCodec;
        _restartTimer.Stop();
        _restartTimer.Interval = TimeSpan.FromSeconds(0.8);
        _restartTimer.Start();
    }

    private void StartSession(string serial, string? model)
    {
        _retryTimer.Stop();
        _lastRequestedSize = null;
        var scale = RasterScale;
        var uiScale = _mode == MirrorMode.LargeScreen ? _settings.LargeScale : _settings.UiScale;
        var (pw, ph) = DisplayPixelSize();
        var config = new ScrcpySession.Config
        {
            Mode = _mode,
            Codec = _codec,
            BitRate = _settings.BitRate,
            MaxFps = _settings.EffectiveMaxFps,
            StartApp = _settings.StartApp,
            ImePolicy = _settings.ImePolicy,
            Dpi = (int)Math.Round(160 * scale * uiScale),
            // 虚拟屏限制最长边，避免超出手机编码器能力
            MaxSize = _mode == MirrorMode.Mirror ? _settings.MirrorMaxSize : 2560,
            DisplayWidth = pw,
            DisplayHeight = ph,
        };

        var s = new ScrcpySession(serial, config);
        var live = new Live(s);
        _live = live;
        _settings.LastSerial = serial;
        _settings.Save();
        SetPhase(OverlayPhase.Connecting($"正在连接 {(model ?? serial).Replace('_', ' ')}…"));

        s.Status += text => _dispatcher.TryEnqueue(() =>
        {
            if (_live == live && !live.ReceivedFrame) SetPhase(OverlayPhase.Connecting(text));
        });
        s.Connected += (name, codec) =>
        {
            // 在视频线程：先建好解码器，后续视频包直接送进去
            var decoder = new VideoDecoder(codec, _presenter!);
            decoder.NeedKeyFrame += () => s.Send(new ControlMessage.ResetVideo());
            live.Decoder = decoder;
            _dispatcher.TryEnqueue(() =>
            {
                if (_live != live) return;
                _deviceName = name;
                _settings.LastDeviceName = name;
                _settings.Save();
                SetPhase(OverlayPhase.Connecting("等待画面…"));
                _clipboard = new ClipboardSync(_dispatcher, s.Send);
                _clipboard.Start();
            });
        };
        s.VideoSessionStarted += (w, h, resized) => _dispatcher.TryEnqueue(() =>
        {
            if (_live != live) return;
            _videoSize = (w, h);
            VideoSizeChanged(w, h, resized);
        });
        s.VideoPacket += p =>
        {
            live.Decoder?.Decode(p.Data, p.IsConfig, p.IsKeyFrame, p.Pts);
            if (p.IsConfig || live.ReceivedFrame) return;
            live.ReceivedFrame = true;
            _dispatcher.TryEnqueue(() =>
            {
                if (_live != live) return;
                ShowVideo(true);
                SetPhase(OverlayPhase.Hidden);
                NotificationBridge.Shared.SetMirroring(true);
            });
        };
        s.DeviceMessageReceived += m =>
        {
            if (m is not DeviceMessage.Clipboard clip) return;
            _dispatcher.TryEnqueue(() =>
            {
                if (_clipboard?.DeviceClipboardChanged(clip.Text) == true)
                    ShowToast("已拷贝到电脑", InfoBarSeverity.Informational, 1.2);
            });
        };
        s.Ended += error => _dispatcher.TryEnqueue(() => SessionEnded(live, error));
        s.Start();
    }

    private void SessionEnded(Live live, Exception? error)
    {
        if (_live != live) return;
        var hadFrame = live.ReceivedFrame;
        Teardown();
        if (!_isActive || _manuallyDisconnected) return;

        // H.265 起不来时自动退回 H.264（部分手机的编码器不兼容）
        if (!hadFrame && _codec == VideoCodec.H265)
        {
            _codec = VideoCodec.H264;
            _settings.VideoCodec = VideoCodec.H264;
            _settings.Save();
            SetPhase(OverlayPhase.Connecting("H.265 不可用，改用 H.264 重试…"));
            ScheduleRetry(0.5);
            return;
        }
        SetPhase(OverlayPhase.Error(error?.Message ?? "手机断开了连接。", DateTimeOffset.Now.AddSeconds(3)));
        ScheduleRetry(3);
    }

    private void ScheduleRetry(double seconds)
    {
        _retryTimer.Stop();
        _retryTimer.Interval = TimeSpan.FromSeconds(seconds);
        _retryTimer.Start();
    }

    private void Teardown()
    {
        var live = _live;
        _live = null;
        if (live == null) return;
        NotificationBridge.Shared.SetMirroring(false);
        _clipboard?.Stop();
        _clipboard = null;
        live.Decoder?.Dispose();
        _presenter?.Clear();
        ShowVideo(false);
        _videoSize = (0, 0);
        NavBar.IsActive = false;
    }

    private void EndSession()
    {
        _retryTimer.Stop();
        _resizeTimer.Stop();
        var s = _live?.Session;
        Teardown();
        s?.Stop();
    }

    // MARK: - 状态与标题

    private void SetPhase(OverlayPhase phase)
    {
        _phase = phase;
        Overlay.SetPhase(phase);
        NavBar.IsActive = phase.Kind == PhaseKind.Hidden;
        RefreshTitle();
    }

    private void RefreshTitle()
    {
        if (_settingsShown) return;
        var title = _deviceName ?? _settings.LastDeviceName ?? "安卓手机";
        AppTitleBar.Title = title;
        AppTitleBar.Subtitle = _phase.Kind switch
        {
            PhaseKind.Hidden => $"{_mode.StatusName()} · {(_live?.Session.IsWireless ?? true ? "无线" : "USB")}",
            PhaseKind.Pairing => "未连接",
            PhaseKind.Connecting => "正在连接…",
            PhaseKind.WaitingAuthorization => "等待手机授权",
            PhaseKind.Error => "已断开 · 正在重连",
            PhaseKind.Disconnected => "已断开",
            _ => "缺少 adb",
        };
        AppWindow.Title = $"{title} – Android Mirror"; // 任务栏和 Alt+Tab 里显示
    }

    private void ShowVideo(bool visible)
    {
        VideoPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // 有画面时黑底；没有画面时透出 Mica，状态卡片在上面
        MirrorHost.Background = visible ? new SolidColorBrush(Colors.Black) : null;
    }

    // MARK: - 模式与尺寸

    private void ModeBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncingMode || sender.SelectedItem?.Tag is not string tag) return;
        if (Enum.TryParse<MirrorMode>(tag, out var mode)) SetMode(mode);
    }

    private void SelectModeItem(MirrorMode mode)
    {
        _syncingMode = true;
        ModeBar.SelectedItem = mode switch
        {
            MirrorMode.VirtualDisplay => ModeLockItem,
            MirrorMode.Mirror => ModeMirrorItem,
            _ => ModeLargeItem,
        };
        _syncingMode = false;
    }

    public void SetMode(MirrorMode newMode)
    {
        SelectModeItem(newMode);
        if (newMode == _mode) return;
        _mode = newMode;
        _settings.Mode = newMode;
        _settings.Save();
        var wasConnected = _live != null;
        EndSession();
        ApplyModeToWindow();
        if (wasConnected || _isActive)
        {
            _manuallyDisconnected = false;
            ConnectIfPossible();
        }
        ShowToast(newMode.StatusName(), InfoBarSeverity.Informational, 1.5);
    }

    private void ApplyModeToWindow()
    {
        RefreshTitle();
        if (_mode != MirrorMode.LargeScreen || IsFullScreen) return;
        // 大屏模式：窗口至少放大到平板/桌面尺寸
        var scale = RasterScale;
        var size = AppWindow.ClientSize;
        var w = Math.Max(size.Width, (int)(1000 * scale));
        var h = Math.Max(size.Height, (int)(700 * scale));
        if (w != size.Width || h != size.Height) AppWindow.ResizeClient(new SizeInt32(w, h));
    }

    /// <summary>画面区域的像素尺寸（对齐到 8，至少 480），作为虚拟屏分辨率。</summary>
    private (int, int) DisplayPixelSize()
    {
        var w = MirrorHost.ActualWidth > 0 ? MirrorHost.ActualWidth : DefaultWidth;
        var h = MirrorHost.ActualHeight > 0 ? MirrorHost.ActualHeight : DefaultHeight - 48;
        var scale = RasterScale;
        // 手机编码器对过小的宽高直接报 unsupported width
        int Align(double v) => Math.Max(480, (int)(v * scale) / 8 * 8);
        return (Align(w), Align(h));
    }

    /// <summary>画面在 MirrorHost 中的实际区域（DIP，等比缩放居中）</summary>
    private Rect ContentRect()
    {
        var (fw, fh) = _videoSize;
        var bw = MirrorHost.ActualWidth;
        var bh = MirrorHost.ActualHeight;
        if (fw <= 0 || fh <= 0 || bw <= 0 || bh <= 0) return new Rect(0, 0, bw, bh);
        var k = Math.Min(bw / fw, bh / fh);
        var w = fw * k;
        var h = fh * k;
        return new Rect((bw - w) / 2, (bh - h) / 2, w, h);
    }

    private void VideoSizeChanged(int width, int height, bool clientResized)
    {
        if (_mode == MirrorMode.Mirror)
        {
            if (IsFullScreen) return;
            // 完全镜像：画面区域按手机比例，窗口高度另加标题栏
            var scale = RasterScale;
            var hostH = Math.Max(MirrorHost.ActualHeight, 400);
            var hostW = Math.Max(Math.Round(hostH * width / height), MinWidth);
            AppWindow.ResizeClient(new SizeInt32((int)(hostW * scale),
                                                 (int)((hostH + AppTitleBar.ActualHeight) * scale)));
        }
        else if (!clientResized)
        {
            // 首次画面：如果手机给的尺寸和窗口不一致，请求一次缩放
            RequestDisplayResize(immediate: true);
        }
    }

    private void MirrorHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePresenterSize();
        RequestDisplayResize(immediate: false);
    }

    private void UpdatePresenterSize()
    {
        if (_presenter == null) return;
        var sx = VideoPanel.CompositionScaleX > 0 ? VideoPanel.CompositionScaleX : (float)RasterScale;
        var sy = VideoPanel.CompositionScaleY > 0 ? VideoPanel.CompositionScaleY : (float)RasterScale;
        _presenter.Resize((int)Math.Round(MirrorHost.ActualWidth * sx), (int)Math.Round(MirrorHost.ActualHeight * sy), sx, sy);
    }

    /// <summary>锁屏/大屏模式：窗口大小变了，虚拟屏跟着变（拖动时防抖 150ms）</summary>
    private void RequestDisplayResize(bool immediate)
    {
        var live = _live;
        if (live == null || !_mode.UsesVirtualDisplay() || !(live.ReceivedFrame || immediate)) return;
        _resizeTimer.Stop();
        _resizeTimer.Interval = TimeSpan.FromMilliseconds(immediate ? 1 : 150);
        _resizeTimer.Start();
    }

    private void SendDisplayResize()
    {
        if (_live is not { } live) return;
        var size = DisplayPixelSize();
        if (_lastRequestedSize == size || _videoSize == size) return;
        _lastRequestedSize = size;
        live.Session.Send(new ControlMessage.ResizeDisplay((ushort)Math.Min(size.Item1, 4096),
                                                          (ushort)Math.Min(size.Item2, 4096)));
    }

    private void ToggleFullScreen()
    {
        AppWindow.SetPresenter(IsFullScreen ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);
    }

    // MARK: - 输入

    private void PressKey(int key, uint meta = 0)
    {
        if (_live is not { ReceivedFrame: true } live) return;
        live.Session.Send(new ControlMessage.InjectKeycode(KeyAction.Down, key, 0, meta));
        live.Session.Send(new ControlMessage.InjectKeycode(KeyAction.Up, key, 0, meta));
    }

    private void OnTextInput(string text)
    {
        if (_live is not { ReceivedFrame: true } live) return;
        var printableAscii = text.All(c => c >= 0x20 && c < 0x7f);
        if (printableAscii) live.Session.Send(new ControlMessage.InjectText(text));
        else _clipboard?.InjectViaPaste(text);
    }

    private void OnFilesDropped(IReadOnlyList<string> paths)
    {
        if (_live is not { } live)
        {
            ShowToast("先连接手机，再把文件拖进来", InfoBarSeverity.Warning, 2.5);
            return;
        }
        var s = live.Session;
        ShowToast("正在传送…", InfoBarSeverity.Informational, 0, 0);
        Task.Run(() =>
        {
            var (ok, message) = FileDrop.Transfer(paths, s.Serial,
                dest => s.Send(new ControlMessage.ScanFile(dest)),
                (index, total, name) => _dispatcher.TryEnqueue(() => ShowToast(
                    total > 1 ? $"正在传送 {index + 1}/{total}：{name}" : $"正在传送 {name}",
                    InfoBarSeverity.Informational, 0, (double)index / Math.Max(total, 1))));
            _dispatcher.TryEnqueue(() => ShowToast(message, ok ? InfoBarSeverity.Success : InfoBarSeverity.Error, ok ? 2.5 : 5));
        });
    }

    /// <summary>画面顶部的临时提示。seconds = 0 表示一直显示（直到下一条）。</summary>
    private void ShowToast(string message, InfoBarSeverity severity, double seconds, double? progress = null)
    {
        Toast.Message = message;
        Toast.Severity = severity;
        Toast.Content = progress is { } p
            ? new ProgressBar { Maximum = 1, Value = p, MinWidth = 240, Margin = new Thickness(0, 0, 0, 12) }
            : null;
        Toast.IsOpen = true;
        _toastTimer.Stop();
        if (seconds > 0)
        {
            _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
            _toastTimer.Start();
        }
    }

    // MARK: - 快捷键（Ctrl+字母会转给手机，所以窗口命令用 Alt 组合）

    private void AddAccelerators()
    {
        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var a = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            a.Invoked += (_, e) =>
            {
                action();
                e.Handled = true;
            };
            Root.KeyboardAccelerators.Add(a);
        }

        Add(VirtualKey.Left, VirtualKeyModifiers.Menu, () =>
        {
            if (_settingsShown) ShowSettings(false); else PressKey(AKey.Back);
        });
        Add(VirtualKey.H, VirtualKeyModifiers.Menu, () => PressKey(AKey.Home));
        Add(VirtualKey.R, VirtualKeyModifiers.Menu, () => PressKey(AKey.AppSwitch));
        Add(VirtualKey.Number1, VirtualKeyModifiers.Control, () => SetMode(MirrorMode.VirtualDisplay));
        Add(VirtualKey.Number2, VirtualKeyModifiers.Control, () => SetMode(MirrorMode.Mirror));
        Add(VirtualKey.Number3, VirtualKeyModifiers.Control, () => SetMode(MirrorMode.LargeScreen));
        Add((VirtualKey)188 /* 逗号 */, VirtualKeyModifiers.Control, () => ShowSettings(!_settingsShown));
        Add(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullScreen);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    // MARK: - 设置页

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => ShowSettings(true);

    private void AppTitleBar_BackRequested(TitleBar sender, object args) => ShowSettings(false);

    public void ShowSettings(bool show)
    {
        if (show == _settingsShown) return;
        _settingsShown = show;
        if (show)
        {
            SettingsFrame.Navigate(typeof(SettingsPage), this);
            SettingsFrame.Visibility = Visibility.Visible;
            // 不折叠镜像区域，避免它的尺寸变成 0 触发虚拟屏缩放
            MirrorHost.Opacity = 0;
            MirrorHost.IsHitTestVisible = false;
            ModeBar.Visibility = Visibility.Collapsed;
            SettingsButton.Visibility = Visibility.Collapsed;
            AppTitleBar.IsBackButtonVisible = true;
            AppTitleBar.Title = "设置";
            AppTitleBar.Subtitle = "";
        }
        else
        {
            SettingsFrame.Visibility = Visibility.Collapsed;
            SettingsFrame.Content = null;
            MirrorHost.Opacity = 1;
            MirrorHost.IsHitTestVisible = true;
            ModeBar.Visibility = Visibility.Visible;
            SettingsButton.Visibility = Visibility.Visible;
            AppTitleBar.IsBackButtonVisible = false;
            RefreshTitle();
            _input.Focus();
        }
    }

    /// <summary>设置页「配对新设备…」：弹出二维码配对对话框。</summary>
    public async void ShowPairingDialog()
    {
        var view = new PairingView();
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "配对新设备",
            Content = view,
            CloseButtonText = "完成",
            DefaultButton = ContentDialogButton.Close,
        };
        view.Start();
        try { await dialog.ShowAsync(); }
        finally { view.Stop(); }
    }

    // MARK: - 主题与窗口位置

    public void ApplyTheme()
    {
        Root.RequestedTheme = _settings.Theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        UpdateCaptionButtons();
    }

    private void UpdateCaptionButtons()
    {
        var tb = AppWindow.TitleBar;
        var dark = Root.ActualTheme == ElementTheme.Dark;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(0x15, 0xff, 0xff, 0xff) : ColorHelper.FromArgb(0x09, 0, 0, 0);
        tb.ButtonHoverForegroundColor = tb.ButtonForegroundColor;
    }

    private void RestoreBounds(double scale)
    {
        if (_settings.WindowBounds is [var x, var y, var w, var h] && w > 0 && h > 0)
        {
            var rect = new RectInt32(x, y, w, h);
            if (DisplayArea.GetFromRect(rect, DisplayAreaFallback.None) != null)
            {
                AppWindow.MoveAndResize(rect);
                return;
            }
        }
        var size = new SizeInt32((int)(DefaultWidth * scale), (int)(DefaultHeight * scale));
        AppWindow.ResizeClient(size);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var outer = AppWindow.Size;
        AppWindow.Move(new PointInt32(area.X + (area.Width - outer.Width) / 2, area.Y + (area.Height - outer.Height) / 2));
    }

    private void SaveBounds()
    {
        if (IsFullScreen || AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }) return;
        var p = AppWindow.Position;
        var s = AppWindow.Size;
        _settings.WindowBounds = [p.X, p.Y, s.Width, s.Height];
        _settings.Save();
    }
}
