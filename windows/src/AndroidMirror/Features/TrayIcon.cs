using System.Windows.Input;
using AndroidMirror.Settings;
using H.NotifyIcon;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AndroidMirror.Features;

/// <summary>
/// 通知区域图标：关闭镜像窗口后 App 留在这里，继续转发手机通知（相当于 Mac 版留在 Dock）。
/// 单击打开镜像；右键菜单：打开镜像、三种模式、退出。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly TaskbarIcon _icon;

    public TrayIcon(App app)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item("打开镜像", () => app.ShowMirrorFromAnyThread()));
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var mode in Enum.GetValues<MirrorMode>())
        {
            menu.Items.Add(Item(mode.StatusName(), () =>
            {
                app.Window?.OpenMirror();
                app.Window?.SetMode(mode);
            }));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("退出 Android Mirror", app.Quit));

        _icon = new TaskbarIcon
        {
            ToolTipText = "Android Mirror",
            IconSource = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"))),
            ContextMenuMode = ContextMenuMode.SecondWindow,
            ContextFlyout = menu,
            NoLeftClickDelay = true,
            LeftClickCommand = new Command(() => app.ShowMirrorFromAnyThread()),
        };
        _icon.ForceCreate(enablesEfficiencyMode: false);
    }

    private static MenuFlyoutItem Item(string text, Action action) =>
        new() { Text = text, Command = new Command(action) };

    public void Dispose() => _icon.Dispose();

    private sealed class Command(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }
}
