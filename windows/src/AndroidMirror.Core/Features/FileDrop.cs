using AndroidMirror.Device;

namespace AndroidMirror.Features;

/// <summary>
/// 拖进窗口的文件：
/// - 图片/视频 → /sdcard/Pictures/AndroidMirror/，并通知相册入库（微信相册可直接选到）
/// - APK → adb install
/// - 其他 → /sdcard/Download/
/// </summary>
public static class FileDrop
{
    public const string MediaDir = "/sdcard/Pictures/AndroidMirror";
    public const string DownloadDir = "/sdcard/Download";

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".bmp", ".avif", ".dng",
        ".mp4", ".mov", ".m4v", ".3gp", ".mkv", ".webm", ".avi",
    };

    /// <summary>在后台线程执行，返回是否全部成功和给用户看的结果描述。</summary>
    public static (bool Ok, string Message) Transfer(IReadOnlyList<string> paths, string serial,
        Action<string> scan, Action<int, int, string> progress)
    {
        var ok = 0;
        var failures = new List<string>();
        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            var name = Path.GetFileName(path);
            progress(i, paths.Count, name);
            try
            {
                var ext = Path.GetExtension(path);
                if (ext.Equals(".apk", StringComparison.OrdinalIgnoreCase))
                {
                    Adb.Check(["install", "-r", path], serial, 300_000);
                }
                else
                {
                    string dest;
                    if (MediaExtensions.Contains(ext))
                    {
                        try { Adb.Shell($"mkdir -p {MediaDir}", serial); } catch { }
                        dest = $"{MediaDir}/{name}";
                    }
                    else
                    {
                        dest = $"{DownloadDir}/{name}";
                    }
                    Adb.Check(["push", path, dest], serial, 300_000);
                    scan(dest);
                }
                ok++;
            }
            catch (Exception e)
            {
                failures.Add($"{name}：{e.Message}");
            }
        }
        if (failures.Count == 0)
            return (true, ok == 1 ? $"已传到手机：{Path.GetFileName(paths[0])}" : $"已传到手机：{ok} 个文件");
        return (false, "传送失败：" + string.Join("；", failures));
    }
}
