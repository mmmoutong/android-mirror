using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AndroidMirror.UI;

public enum PhaseKind { Hidden, Pairing, Connecting, WaitingAuthorization, Error, Disconnected, AdbMissing }

/// <summary>镜像区域的状态（决定标题栏副标题和画面上的卡片）。</summary>
public sealed record OverlayPhase(PhaseKind Kind, string Text = "", DateTimeOffset? RetryAt = null)
{
    public static readonly OverlayPhase Hidden = new(PhaseKind.Hidden);
    public static readonly OverlayPhase Pairing = new(PhaseKind.Pairing);
    public static readonly OverlayPhase WaitingAuthorization = new(PhaseKind.WaitingAuthorization);
    public static readonly OverlayPhase Disconnected = new(PhaseKind.Disconnected);
    public static readonly OverlayPhase AdbMissing = new(PhaseKind.AdbMissing);
    public static OverlayPhase Connecting(string text) => new(PhaseKind.Connecting, text);
    public static OverlayPhase Error(string text, DateTimeOffset? retryAt) => new(PhaseKind.Error, text, retryAt);
}

/// <summary>叠在画面上的状态：配对引导，或连接中 / 授权 / 出错 / 已断开的卡片。</summary>
public sealed partial class StatusOverlay : UserControl
{
    public event Action? RetryClicked;
    public event Action? ReconnectClicked;

    private OverlayPhase _phase = OverlayPhase.Hidden;
    private readonly DispatcherTimer _countdown = new() { Interval = TimeSpan.FromSeconds(1) };

    public StatusOverlay()
    {
        InitializeComponent();
        _countdown.Tick += (_, _) => UpdateCountdown();
    }

    public void SetPhase(OverlayPhase phase)
    {
        var wasPairing = _phase.Kind == PhaseKind.Pairing;
        _phase = phase;
        _countdown.Stop();

        var pairing = phase.Kind == PhaseKind.Pairing;
        PairingPanel.Visibility = pairing ? Visibility.Visible : Visibility.Collapsed;
        if (pairing && !wasPairing) Pairing.Start();
        if (!pairing && wasPairing) Pairing.Stop();

        var card = phase.Kind is not (PhaseKind.Hidden or PhaseKind.Pairing);
        Card.Visibility = card ? Visibility.Visible : Visibility.Collapsed;
        // 没有卡片时不挡住画面上的点击
        IsHitTestVisible = phase.Kind != PhaseKind.Hidden;
        if (!card) return;

        CardProgress.IsActive = phase.Kind == PhaseKind.Connecting;
        CardProgress.Visibility = phase.Kind == PhaseKind.Connecting ? Visibility.Visible : Visibility.Collapsed;
        CardIcon.Visibility = phase.Kind == PhaseKind.Connecting ? Visibility.Collapsed : Visibility.Visible;
        CardIcon.Foreground = (Brush)Application.Current.Resources[
            phase.Kind == PhaseKind.Error ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush"];
        CardButton.Visibility = Visibility.Collapsed;
        CardText.Visibility = Visibility.Visible;

        switch (phase.Kind)
        {
            case PhaseKind.Connecting:
                CardTitle.Text = phase.Text;
                CardText.Visibility = Visibility.Collapsed;
                break;
            case PhaseKind.WaitingAuthorization:
                CardIcon.Glyph = ""; // Permissions
                CardTitle.Text = "请在手机上允许调试";
                CardText.Text = "手机屏幕上会弹出「允许调试吗？」，勾选「一律允许」后点「允许」。";
                break;
            case PhaseKind.Error:
                CardIcon.Glyph = ""; // Warning
                CardTitle.Text = "连接已断开";
                CardButton.Content = "立即重试";
                CardButton.Visibility = Visibility.Visible;
                UpdateCountdown();
                if (phase.RetryAt != null) _countdown.Start();
                break;
            case PhaseKind.Disconnected:
                CardIcon.Glyph = ""; // Pause
                CardTitle.Text = "已断开连接";
                CardText.Visibility = Visibility.Collapsed;
                CardButton.Content = "重新连接";
                CardButton.Visibility = Visibility.Visible;
                break;
            case PhaseKind.AdbMissing:
                CardIcon.Glyph = ""; // Package
                CardTitle.Text = "缺少 Android 平台工具";
                CardText.Text = "Android Mirror 通过 adb 连接手机，但安装目录里没有 adb.exe。请重新运行 scripts\\build.ps1 和 install.ps1。";
                break;
        }
    }

    private void UpdateCountdown()
    {
        if (_phase.Kind != PhaseKind.Error) return;
        var text = _phase.Text;
        if (_phase.RetryAt is { } at)
        {
            var left = (int)Math.Ceiling((at - DateTimeOffset.Now).TotalSeconds);
            text += left > 0 ? $"\n{left} 秒后自动重连" : "\n正在重连…";
            if (left <= 0) _countdown.Stop();
        }
        CardText.Text = text;
    }

    private void CardButton_Click(object sender, RoutedEventArgs e)
    {
        if (_phase.Kind == PhaseKind.Disconnected) ReconnectClicked?.Invoke();
        else RetryClicked?.Invoke();
    }
}
