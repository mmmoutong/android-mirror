using System.Text.Json;
using System.Text.Json.Serialization;

namespace AndroidMirror.Settings;

public enum MirrorMode
{
    /// <summary>锁屏模式：在手机上新建虚拟屏（手机尺寸布局），主屏可以锁定熄灭</summary>
    VirtualDisplay,
    /// <summary>完全镜像：镜像手机真实屏幕</summary>
    Mirror,
    /// <summary>大屏模式：虚拟屏 + 低 DPI，App 使用平板布局</summary>
    LargeScreen,
}

public static class MirrorModeExtensions
{
    public static string Title(this MirrorMode m) => m switch
    {
        MirrorMode.VirtualDisplay => "锁屏",
        MirrorMode.Mirror => "完全镜像",
        _ => "大屏",
    };

    /// <summary>标题栏副标题里的名字</summary>
    public static string StatusName(this MirrorMode m) => m switch
    {
        MirrorMode.VirtualDisplay => "锁屏模式",
        MirrorMode.Mirror => "完全镜像",
        _ => "大屏模式",
    };

    public static bool UsesVirtualDisplay(this MirrorMode m) => m != MirrorMode.Mirror;
}

public enum VideoCodec : uint
{
    H264 = 0x6832_3634,
    H265 = 0x6832_3635,
    AV1 = 0x0061_7631,
}

public static class VideoCodecExtensions
{
    public static string ServerName(this VideoCodec c) => c switch
    {
        VideoCodec.H264 => "h264",
        VideoCodec.H265 => "h265",
        _ => "av1",
    };
}

/// <summary>
/// 用户偏好，保存在 %LOCALAPPDATA%\AndroidMirror\settings.json。
/// 键名和默认值与 Mac 版的 Settings.swift 一致。
/// </summary>
public sealed class AppSettings
{
    public MirrorMode Mode { get; set; } = MirrorMode.VirtualDisplay;
    /// <summary>虚拟屏模式连接后自动打开的 App（包名，空则不打开），默认微信</summary>
    public string StartApp { get; set; } = "com.tencent.mm";
    public string Codec { get; set; } = "h265";
    public int BitRateMbps { get; set; } = 16;
    public int MaxFps { get; set; } = 60;
    /// <summary>锁屏模式界面缩放：1.0 表示 1 个设备无关像素 = 1dp</summary>
    public double UiScale { get; set; } = 1.0;
    /// <summary>大屏模式界面缩放：越小越接近平板布局（小于 0.75 时一般会进入平板布局）</summary>
    public double LargeScale { get; set; } = 0.6;
    /// <summary>完全镜像时的最长边上限（0 = 原始分辨率）</summary>
    public int MirrorMaxSize { get; set; }
    /// <summary>虚拟屏上的输入法策略：hide（不弹手机软键盘）/ local / fallback</summary>
    public string ImePolicy { get; set; } = "hide";
    public string? LastSerial { get; set; }
    /// <summary>上次连接的设备名（未连接时作为窗口标题）</summary>
    public string? LastDeviceName { get; set; }
    public double ScrollSpeed { get; set; } = 1.0;
    public bool ShowNotifications { get; set; } = true;
    /// <summary>关闭窗口后留在通知区域，继续转发手机通知</summary>
    public bool KeepInTray { get; set; } = true;
    /// <summary>system / light / dark</summary>
    public string Theme { get; set; } = "system";
    /// <summary>窗口位置和大小（物理像素），null 表示居中</summary>
    public int[]? WindowBounds { get; set; }

    [JsonIgnore] public VideoCodec VideoCodec
    {
        get => Codec == "h264" ? VideoCodec.H264 : VideoCodec.H265;
        set => Codec = value.ServerName();
    }

    [JsonIgnore] public int BitRate => Math.Max(1, BitRateMbps) * 1_000_000;
    [JsonIgnore] public int EffectiveMaxFps => Math.Max(10, MaxFps);
    [JsonIgnore] public double EffectiveScrollSpeed => Math.Max(0.25, ScrollSpeed);

    // MARK: 读写

    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndroidMirror");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Current { get; } = Load();

    /// <summary>画质、分辨率类设置改变，需要重建会话</summary>
    public static event Action? DisplaySettingsChanged;

    public static void NotifyDisplaySettingsChanged()
    {
        Current.Save();
        DisplaySettingsChanged?.Invoke();
    }

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch
        {
            // 文件损坏时用默认值
        }
        return new AppSettings();
    }

    private readonly object _saveLock = new();

    public void Save()
    {
        lock (_saveLock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch
            {
                // 保存失败不影响使用
            }
        }
    }
}
