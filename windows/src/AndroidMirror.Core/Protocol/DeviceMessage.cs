using System.Buffers.Binary;
using System.Text;
using AndroidMirror.Session;

namespace AndroidMirror.Protocol;

/// <summary>手机 → 电脑的设备消息（对照 app/src/device_msg.c）。</summary>
public abstract record DeviceMessage
{
    public sealed record Clipboard(string Text) : DeviceMessage;
    public sealed record AckClipboard(ulong Sequence) : DeviceMessage;
    public sealed record UhidOutput(ushort Id, byte[] Data) : DeviceMessage;

    /// <summary>从连接中读取一条完整消息。</summary>
    public static DeviceMessage Read(Connection c)
    {
        var type = c.ReadExactly(1)[0];
        switch (type)
        {
            case 0:
            {
                var len = (int)BinaryPrimitives.ReadUInt32BigEndian(c.ReadExactly(4));
                var text = len > 0 ? c.ReadExactly(len) : [];
                return new Clipboard(Encoding.UTF8.GetString(text));
            }
            case 1:
                return new AckClipboard(BinaryPrimitives.ReadUInt64BigEndian(c.ReadExactly(8)));
            case 2:
            {
                var head = c.ReadExactly(4);
                var id = BinaryPrimitives.ReadUInt16BigEndian(head);
                var size = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2));
                return new UhidOutput(id, size > 0 ? c.ReadExactly(size) : []);
            }
            default:
                throw new IOException($"未知的设备消息类型 {type}");
        }
    }
}
