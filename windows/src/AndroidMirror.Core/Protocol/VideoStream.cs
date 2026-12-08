using System.Buffers.Binary;
using System.Text;
using AndroidMirror.Session;
using AndroidMirror.Settings;

namespace AndroidMirror.Protocol;

/// <summary>视频流事件。</summary>
public abstract record VideoEvent
{
    /// <summary>新的采集会话（启动、旋转、虚拟屏尺寸变化时）。ClientResized 表示是本端请求的缩放导致的。</summary>
    public sealed record SessionStarted(int Width, int Height, bool ClientResized) : VideoEvent;
    public sealed record Packet(byte[] Data, bool IsConfig, bool IsKeyFrame, ulong Pts) : VideoEvent;
}

/// <summary>scrcpy 视频流解析（对照 doc/develop.md「Video and audio」）。</summary>
public sealed class VideoStreamReader(Connection connection)
{
    /// <summary>第一条 socket 上的设备名（64 字节，\0 结尾）。</summary>
    public string ReadDeviceName()
    {
        var raw = connection.ReadExactly(64);
        var end = Array.IndexOf(raw, (byte)0);
        return Encoding.UTF8.GetString(raw, 0, end < 0 ? raw.Length : end);
    }

    public VideoCodec ReadCodec()
    {
        var id = BinaryPrimitives.ReadUInt32BigEndian(connection.ReadExactly(4));
        if (!Enum.IsDefined(typeof(VideoCodec), id))
            throw new IOException($"不支持的视频编码 0x{id:x8}");
        return (VideoCodec)id;
    }

    public VideoEvent Next()
    {
        var header = connection.ReadExactly(12);
        return Parse(header, size => connection.ReadExactly(size));
    }

    /// <summary>解析 12 字节包头（测试也用这个函数）。</summary>
    internal static VideoEvent Parse(byte[] header, Func<int, byte[]> readBody)
    {
        if ((header[0] & 0x80) != 0)
        {
            var resized = (header[3] & 0x01) != 0;
            return new VideoEvent.SessionStarted(
                (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)),
                (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)),
                resized);
        }
        var ptsAndFlags = BinaryPrimitives.ReadUInt64BigEndian(header);
        var isConfig = (ptsAndFlags & (1UL << 62)) != 0;
        var isKey = (ptsAndFlags & (1UL << 61)) != 0;
        var pts = ptsAndFlags & ((1UL << 61) - 1);
        var size = (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
        if (size <= 0 || size >= 64 << 20) throw new IOException($"异常的视频包大小 {size}");
        return new VideoEvent.Packet(readBody(size), isConfig, isKey, pts);
    }
}
