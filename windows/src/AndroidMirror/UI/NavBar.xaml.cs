using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AndroidMirror.UI;

/// <summary>画面底部的安卓三键悬浮条（对应 Mac 版 NavCapsule）。</summary>
public sealed partial class NavBar : UserControl
{
    public event Action? BackClicked;
    public event Action? HomeClicked;
    public event Action? RecentsClicked;

    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(2.5);
    private readonly DispatcherTimer _hideTimer = new() { Interval = IdleDelay };
    private bool _hovering;
    private bool _isActive;

    public NavBar()
    {
        InitializeComponent();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!_hovering) SetShown(false);
        };
        SetShown(false);
    }

    /// <summary>有画面时才可用；没有画面时隐藏。</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            if (!value) SetShown(false);
        }
    }

    /// <summary>鼠标在画面上移动：显示，并重新计时。</summary>
    public void PointerActivity()
    {
        if (!_isActive) return;
        SetShown(true);
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    /// <summary>鼠标离开窗口或开始打字：立即隐藏。</summary>
    public void Dismiss()
    {
        if (_hovering) return;
        _hideTimer.Stop();
        SetShown(false);
    }

    private void SetShown(bool shown)
    {
        Bar.Opacity = shown ? 1 : 0;
        // 隐藏时不拦截画面上的点击
        Bar.IsHitTestVisible = shown;
    }

    private void Bar_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hovering = true;
        _hideTimer.Stop();
    }

    private void Bar_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hovering = false;
        _hideTimer.Start();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackClicked?.Invoke();
    private void Home_Click(object sender, RoutedEventArgs e) => HomeClicked?.Invoke();
    private void Recents_Click(object sender, RoutedEventArgs e) => RecentsClicked?.Invoke();
}
