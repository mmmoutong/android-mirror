using System.Reflection;
using AndroidMirror.Device;
using AndroidMirror.Session;
using AndroidMirror.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;

namespace AndroidMirror.UI;

/// <summary>设置页（通用 / 画面 / 设备 / 关于），键名和取值与 Mac 版一致。</summary>
public sealed partial class SettingsPage : Page
{
    private const string WeChat = "com.tencent.mm";
    private static readonly int[] BitRates = [4, 8, 12, 16, 24, 32];
    private static readonly int[] FrameRates = [30, 60, 90, 120];

    private readonly AppSettings _s = AppSettings.Current;
    private MainWindow? _window;
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        foreach (var b in BitRates) BitRateBox.Items.Add(new ComboBoxItem { Content = $"{b} Mbps", Tag = b });
        foreach (var f in FrameRates) FpsBox.Items.Add(new ComboBoxItem { Content = $"{f} fps", Tag = f });
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _window = e.Parameter as MainWindow;
        _loading = true;

        // 通用
        var custom = _s.StartApp != WeChat && _s.StartApp.Length > 0;
        Select(StartAppBox, _s.StartApp == WeChat ? "wechat" : custom ? "custom" : "none");
        CustomAppBox.Text = custom ? _s.StartApp : "";
        CustomAppCard.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        NotificationsSwitch.IsOn = _s.ShowNotifications;
        TraySwitch.IsOn = _s.KeepInTray;
        ScrollSlider.Value = _s.ScrollSpeed;
        Select(ThemeBox, _s.Theme);

        // 画面
        LockScaleSlider.Value = _s.UiScale;
        LargeScaleSlider.Value = _s.LargeScale;
        SyncLayout(LockLayoutButtons, LockScaleText, LockLayoutExpander, _s.UiScale);
        SyncLayout(LargeLayoutButtons, LargeScaleText, LargeLayoutExpander, _s.LargeScale);
        Select(MirrorSizeBox, _s.MirrorMaxSize.ToString());
        Select(CodecBox, _s.Codec);
        Select(BitRateBox, Nearest(BitRates, _s.BitRateMbps));
        Select(FpsBox, Nearest(FrameRates, _s.MaxFps));

        // 关于
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version != null ? $"版本 {version.Major}.{version.Minor}.{version.Build}" : "";
        ServerCard.Content = ScrcpySession.ServerVersion;

        _loading = false;
        LoadDevice();
    }

    private static void Select(Selector box, object tag)
    {
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag?.ToString(), tag.ToString()))
                           ?? box.Items.FirstOrDefault();
    }

    private static int Nearest(int[] values, int v) => values.OrderBy(x => Math.Abs(x - v)).First();

    private static string? SelectedTag(Selector box) => (box.SelectedItem as ComboBoxItem)?.Tag?.ToString();

    // MARK: 通用

    private void StartAppBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var tag = SelectedTag(StartAppBox);
        CustomAppCard.Visibility = tag == "custom" ? Visibility.Visible : Visibility.Collapsed;
        if (_loading) return;
        _s.StartApp = tag switch
        {
            "wechat" => WeChat,
            "none" => "",
            _ => CustomAppBox.Text.Trim(),
        };
        _s.Save();
        if (tag == "custom") CustomAppBox.Focus(FocusState.Programmatic);
    }

    private void CustomAppBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (SelectedTag(StartAppBox) != "custom") return;
        _s.StartApp = CustomAppBox.Text.Trim();
        _s.Save();
    }

    private void NotificationsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _s.ShowNotifications = NotificationsSwitch.IsOn;
        _s.Save();
    }

    private void TraySwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _s.KeepInTray = TraySwitch.IsOn;
        _s.Save();
    }

    private void ScrollSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        _s.ScrollSpeed = e.NewValue;
        _s.Save();
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SelectedTag(ThemeBox) is not { } theme) return;
        _s.Theme = theme;
        _s.Save();
        _window?.ApplyTheme();
    }

    // MARK: 画面（改动后会话自动重连）

    /// <summary>布局预设：手机 = 100%，平板 = 60%；滑块在其他位置时两个都不选。</summary>
    private void SyncLayout(RadioButtons buttons, TextBlock text, CommunityToolkit.WinUI.Controls.SettingsExpander expander, double scale)
    {
        var wasLoading = _loading;
        _loading = true;
        buttons.SelectedIndex = Math.Abs(scale - 1.0) < 0.001 ? 0 : Math.Abs(scale - 0.6) < 0.001 ? 1 : -1;
        _loading = wasLoading;
        var percent = $"{Math.Round(scale * 100)}%";
        text.Text = percent;
        var layout = buttons.SelectedIndex switch { 0 => "手机", 1 => "平板", _ => "自定义" };
        expander.Content = new TextBlock
        {
            Text = $"{layout} · {percent}",
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
    }

    private void LockLayout_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LockLayoutButtons.SelectedIndex < 0) return;
        LockScaleSlider.Value = LockLayoutButtons.SelectedIndex == 0 ? 1.0 : 0.6;
    }

    private void LargeLayout_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LargeLayoutButtons.SelectedIndex < 0) return;
        LargeScaleSlider.Value = LargeLayoutButtons.SelectedIndex == 0 ? 1.0 : 0.6;
    }

    private void LockScale_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        _s.UiScale = Math.Round(e.NewValue, 2);
        SyncLayout(LockLayoutButtons, LockScaleText, LockLayoutExpander, _s.UiScale);
        AppSettings.NotifyDisplaySettingsChanged();
    }

    private void LargeScale_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        _s.LargeScale = Math.Round(e.NewValue, 2);
        SyncLayout(LargeLayoutButtons, LargeScaleText, LargeLayoutExpander, _s.LargeScale);
        AppSettings.NotifyDisplaySettingsChanged();
    }

    private void MirrorSizeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !int.TryParse(SelectedTag(MirrorSizeBox), out var v)) return;
        _s.MirrorMaxSize = v;
        AppSettings.NotifyDisplaySettingsChanged();
    }

    private void CodecBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SelectedTag(CodecBox) is not { } codec) return;
        _s.Codec = codec;
        AppSettings.NotifyDisplaySettingsChanged();
    }

    private void BitRateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !int.TryParse(SelectedTag(BitRateBox), out var v)) return;
        _s.BitRateMbps = v;
        AppSettings.NotifyDisplaySettingsChanged();
    }

    private void FpsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !int.TryParse(SelectedTag(FpsBox), out var v)) return;
        _s.MaxFps = v;
        AppSettings.NotifyDisplaySettingsChanged();
    }

    // MARK: 设备

    private async void LoadDevice()
    {
        DeviceProgress.IsActive = true;
        var info = await Task.Run(DeviceInfo.Load);
        DeviceProgress.IsActive = false;
        if (info == null)
        {
            DeviceCard.Header = "没有连接手机";
            DeviceCard.Description = "打开手机的「无线调试」，或配对一台新手机。";
            DisconnectButton.IsEnabled = false;
            CompanionText.Text = "—";
            return;
        }
        DeviceCard.Header = info.Name;
        DeviceCard.Description = $"{info.Android} · {info.Connection}";
        DisconnectButton.IsEnabled = true;
        CompanionText.Text = info.Companion;
    }

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        _window?.Disconnect();
        DisconnectButton.IsEnabled = false;
    }

    private void PairCard_Click(object sender, RoutedEventArgs e) => _window?.ShowPairingDialog();
}
