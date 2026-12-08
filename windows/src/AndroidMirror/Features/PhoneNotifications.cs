using System.Security.Cryptography;
using System.Text;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace AndroidMirror.Features;

/// <summary>
/// 把手机通知显示成 Windows 通知（只显示，不能回复）。点击通知打开镜像窗口。
/// </summary>
public static class PhoneNotifications
{
    private static bool _registered;

    public static void Initialize(Action onActivated)
    {
        try
        {
            var manager = AppNotificationManager.Default;
            manager.NotificationInvoked += (_, _) => onActivated();
            // 未打包的 App：显式给出名称和图标，通知中心里显示「Android Mirror」
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png");
            manager.Register("Android Mirror", new Uri(icon));
            _registered = true;
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine($"[notify] 注册 Windows 通知失败：{e.Message}");
        }
    }

    public static void Unregister()
    {
        if (!_registered) return;
        try { AppNotificationManager.Default.Unregister(); } catch { }
        _registered = false;
    }

    public static void Show(NotificationBridge.PhoneNotification n)
    {
        if (!_registered) return;
        var title = n.Title.Length > 0 ? n.Title : n.App;
        var builder = new AppNotificationBuilder()
            .AddText(title)
            .SetTag(Short(n.Key))
            .SetGroup(Short(n.Package.Length > 0 ? n.Package : "phone"));
        if (n.Text.Length > 0) builder.AddText(n.Text);
        if (n.Title.Length > 0 && n.App.Length > 0) builder.SetAttributionText(n.App);
        try { AppNotificationManager.Default.Show(builder.BuildNotification()); } catch { }
    }

    public static async void Remove(string key)
    {
        if (!_registered) return;
        try { await AppNotificationManager.Default.RemoveByTagAsync(Short(key)); } catch { }
    }

    /// <summary>Windows 通知的 tag / group 最长 64 个字符，手机的 key 可能更长：取哈希。</summary>
    private static string Short(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..32];
}
