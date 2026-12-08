using System.Buffers.Binary;
using System.Text;

namespace AndroidMirror.Protocol;

public enum KeyAction : byte { Down = 0, Up = 1 }
public enum MotionAction : byte { Down = 0, Up = 1, Move = 2, Cancel = 3 }

/// <summary>触摸坐标，必须以当前视频帧尺寸为基准，否则手机端会丢弃事件。</summary>
public readonly record struct Position(int X, int Y, ushort FrameWidth, ushort FrameHeight);

/// <summary>
/// scrcpy 5.0.1 控制消息（电脑 → 手机），序列化格式对照 app/src/control_msg.c，
/// 与 Mac 版 ControlMessage.swift 逐字节一致（见 tests/AndroidMirror.Protocol.Tests）。
/// 协议没有兼容性保证：升级 scrcpy-server 时必须逐项核对。
/// </summary>
public abstract record ControlMessage
{
    public const ulong PointerFinger = unchecked((ulong)-2L);
    public const ulong PointerVirtualFinger = unchecked((ulong)-3L);
    public const int InjectTextMaxBytes = 300;
    public const int ClipboardMaxBytes = (1 << 18) - 14;

    /// <summary>与 enum sc_control_msg_type 的顺序一致</summary>
    protected abstract byte TypeId { get; }

    protected virtual void WriteBody(BeWriter w) { }

    public byte[] Serialize()
    {
        var w = new BeWriter();
        w.U8(TypeId);
        WriteBody(w);
        return w.ToArray();
    }

    public sealed record InjectKeycode(KeyAction Action, int Keycode, uint RepeatCount = 0, uint MetaState = 0) : ControlMessage
    {
        protected override byte TypeId => 0;
        protected override void WriteBody(BeWriter w)
        {
            w.U8((byte)Action);
            w.I32(Keycode);
            w.U32(RepeatCount);
            w.U32(MetaState);
        }
    }

    public sealed record InjectText(string Text) : ControlMessage
    {
        protected override byte TypeId => 1;
        protected override void WriteBody(BeWriter w) => w.String(Text, InjectTextMaxBytes, 4);
    }

    public sealed record InjectTouch(MotionAction Action, ulong PointerId, Position Position, float Pressure,
                                     uint ActionButton = 0, uint Buttons = 0) : ControlMessage
    {
        protected override byte TypeId => 2;
        protected override void WriteBody(BeWriter w)
        {
            w.U8((byte)Action);
            w.U64(PointerId);
            w.Position(Position);
            w.U16(U16Fp(Pressure));
            w.U32(ActionButton);
            w.U32(Buttons);
        }
    }

    /// <summary>hscroll / vscroll 以「滚轮格」为单位，范围 ±16。</summary>
    public sealed record InjectScroll(Position Position, float HScroll, float VScroll, uint Buttons = 0) : ControlMessage
    {
        protected override byte TypeId => 3;
        protected override void WriteBody(BeWriter w)
        {
            w.Position(Position);
            w.U16(unchecked((ushort)I16Fp(Math.Clamp(HScroll / 16, -1f, 1f))));
            w.U16(unchecked((ushort)I16Fp(Math.Clamp(VScroll / 16, -1f, 1f))));
            w.U32(Buttons);
        }
    }

    public sealed record BackOrScreenOn(KeyAction Action) : ControlMessage
    {
        protected override byte TypeId => 4;
        protected override void WriteBody(BeWriter w) => w.U8((byte)Action);
    }

    public sealed record ExpandNotificationPanel : ControlMessage { protected override byte TypeId => 5; }
    public sealed record ExpandSettingsPanel : ControlMessage { protected override byte TypeId => 6; }
    public sealed record CollapsePanels : ControlMessage { protected override byte TypeId => 7; }

    /// <summary>copyKey：0 不按键，1 复制，2 剪切</summary>
    public sealed record GetClipboard(byte CopyKey) : ControlMessage
    {
        protected override byte TypeId => 8;
        protected override void WriteBody(BeWriter w) => w.U8(CopyKey);
    }

    public sealed record SetClipboard(ulong Sequence, string Text, bool Paste) : ControlMessage
    {
        protected override byte TypeId => 9;
        protected override void WriteBody(BeWriter w)
        {
            w.U64(Sequence);
            w.U8(Paste ? (byte)1 : (byte)0);
            w.String(Text, ClipboardMaxBytes, 4);
        }
    }

    public sealed record SetDisplayPower(bool On) : ControlMessage
    {
        protected override byte TypeId => 10;
        protected override void WriteBody(BeWriter w) => w.U8(On ? (byte)1 : (byte)0);
    }

    public sealed record RotateDevice : ControlMessage { protected override byte TypeId => 11; }

    // 12-14 UHID，15 OPEN_HARD_KEYBOARD_SETTINGS

    public sealed record StartApp(string Name) : ControlMessage
    {
        protected override byte TypeId => 16;
        protected override void WriteBody(BeWriter w) => w.String(Name, 255, 1);
    }

    public sealed record ResetVideo : ControlMessage { protected override byte TypeId => 17; }

    // 18-20 camera

    public sealed record ResizeDisplay(ushort Width, ushort Height) : ControlMessage
    {
        protected override byte TypeId => 21;
        protected override void WriteBody(BeWriter w)
        {
            w.U16(Width);
            w.U16(Height);
        }
    }

    public sealed record ScanFile(string Path) : ControlMessage
    {
        protected override byte TypeId => 22;
        protected override void WriteBody(BeWriter w) => w.String(Path, 256, 4);
    }

    /// <summary>float [0,1] → u16 定点</summary>
    public static ushort U16Fp(float f)
    {
        var u = (uint)(Math.Clamp(f, 0f, 1f) * 65536f);
        return (ushort)Math.Min(u, 0xffffu);
    }

    /// <summary>float [-1,1] → i16 定点</summary>
    public static short I16Fp(float f)
    {
        var i = (int)(f * 32768f);
        return (short)Math.Clamp(i, -0x8000, 0x7fff);
    }
}

/// <summary>大端写入器。</summary>
public sealed class BeWriter
{
    private readonly MemoryStream _s = new();
    private readonly byte[] _buf = new byte[8];

    public void U8(byte v) => _s.WriteByte(v);
    public void U16(ushort v) { BinaryPrimitives.WriteUInt16BigEndian(_buf, v); _s.Write(_buf, 0, 2); }
    public void U32(uint v) { BinaryPrimitives.WriteUInt32BigEndian(_buf, v); _s.Write(_buf, 0, 4); }
    public void I32(int v) { BinaryPrimitives.WriteInt32BigEndian(_buf, v); _s.Write(_buf, 0, 4); }
    public void U64(ulong v) { BinaryPrimitives.WriteUInt64BigEndian(_buf, v); _s.Write(_buf, 0, 8); }

    public void Position(Position p)
    {
        I32(p.X);
        I32(p.Y);
        U16(p.FrameWidth);
        U16(p.FrameHeight);
    }

    /// <summary>写入按 UTF-8 字符边界截断的字符串，前缀长度字段（1 或 4 字节）。</summary>
    public void String(string s, int maxBytes, int lengthBytes)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var count = bytes.Length;
        if (count > maxBytes)
        {
            count = maxBytes;
            // 不要截在多字节字符中间（UTF-8 续字节形如 10xxxxxx）
            while (count > 0 && (bytes[count] & 0xC0) == 0x80) count--;
        }
        if (lengthBytes == 1) U8((byte)count); else U32((uint)count);
        _s.Write(bytes, 0, count);
    }

    public byte[] ToArray() => _s.ToArray();
}
