using AndroidMirror.Device;
using AndroidMirror.Protocol;
using Xunit;

namespace AndroidMirror.Tests;

/// <summary>
/// 控制消息的序列化必须和 Mac 版（ControlMessage.swift）逐字节一致。
/// 期望值由 Mac 版代码生成（同样的输入，输出十六进制）。
/// </summary>
public class ControlMessageTests
{
    private static readonly Position Pos = new(100, 200, 1080, 2400);

    private static readonly Dictionary<string, string> Expected = new()
    {
        ["keycode"] = "0000000000420000000000003000",
        ["keycodeUp"] = "0001000000040000000200000041",
        ["text"] = "010000000c68656c6c6f20e4b896e7958c",
        ["textTruncated"] = "010000012a61" + string.Concat(Enumerable.Repeat("e4b8ad", 99)),
        ["touchDown"] = "0200fffffffffffffffe00000064000000c804380960ffff0000000000000000",
        ["touchMove"] = "0202000000000000000700000064000000c80438096080000000000100000003",
        ["touchUp"] = "0201fffffffffffffffd00000064000000c80438096000000000000000000000",
        ["scroll"] = "0300000064000000c8043809600c00e80000000000",
        ["scrollClamp"] = "0300000064000000c8043809607fff800000000000",
        ["back"] = "0401",
        ["expand"] = "05",
        ["getClipboard"] = "0801",
        ["setClipboard"] = "09000000000000002a010000000fe5a48de588b6e79a84e69687e5ad97",
        ["power"] = "0a01",
        ["startApp"] = "100e636f6d2e74656e63656e742e6d6d",
        ["reset"] = "11",
        ["resize"] = "1504c00550",
        ["scan"] = "16000000162f7364636172642f446f776e6c6f61642f612e6a7067",
    };

    public static IEnumerable<object[]> Cases() =>
    [
        ["keycode", new ControlMessage.InjectKeycode(KeyAction.Down, 66, 0, 0x3000)],
        ["keycodeUp", new ControlMessage.InjectKeycode(KeyAction.Up, 4, 2, 0x41)],
        ["text", new ControlMessage.InjectText("hello 世界")],
        ["textTruncated", new ControlMessage.InjectText("a" + new string('中', 150))],
        ["touchDown", new ControlMessage.InjectTouch(MotionAction.Down, ControlMessage.PointerFinger, Pos, 1)],
        ["touchMove", new ControlMessage.InjectTouch(MotionAction.Move, 7, Pos, 0.5f, 1, 3)],
        ["touchUp", new ControlMessage.InjectTouch(MotionAction.Up, ControlMessage.PointerVirtualFinger, Pos, 0)],
        ["scroll", new ControlMessage.InjectScroll(Pos, 1.5f, -3)],
        ["scrollClamp", new ControlMessage.InjectScroll(Pos, 40, -40)],
        ["back", new ControlMessage.BackOrScreenOn(KeyAction.Up)],
        ["expand", new ControlMessage.ExpandNotificationPanel()],
        ["getClipboard", new ControlMessage.GetClipboard(1)],
        ["setClipboard", new ControlMessage.SetClipboard(42, "复制的文字", true)],
        ["power", new ControlMessage.SetDisplayPower(true)],
        ["startApp", new ControlMessage.StartApp("com.tencent.mm")],
        ["reset", new ControlMessage.ResetVideo()],
        ["resize", new ControlMessage.ResizeDisplay(1216, 1360)],
        ["scan", new ControlMessage.ScanFile("/sdcard/Download/a.jpg")],
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesMacImplementation(string name, ControlMessage message)
    {
        Assert.Equal(Expected[name], Convert.ToHexString(message.Serialize()).ToLowerInvariant());
    }
}

public class VideoStreamTests
{
    [Fact]
    public void ParsesSessionPacket()
    {
        // MSB 置位 = 会话包；第 4 字节最低位 = 本端请求的缩放
        var header = Convert.FromHexString("800000010000044000000598");
        var e = Assert.IsType<VideoEvent.SessionStarted>(VideoStreamReader.Parse(header, _ => []));
        Assert.Equal((1088, 1432, true), (e.Width, e.Height, e.ClientResized));
    }

    [Fact]
    public void ParsesMediaPacketFlags()
    {
        // config 标志（bit 62）+ PTS 0x1234，大小 3
        var header = Convert.FromHexString("400000000000123400000003");
        var e = Assert.IsType<VideoEvent.Packet>(VideoStreamReader.Parse(header, n => new byte[n]));
        Assert.True(e.IsConfig);
        Assert.False(e.IsKeyFrame);
        Assert.Equal(0x1234UL, e.Pts);
        Assert.Equal(3, e.Data.Length);

        var key = Convert.FromHexString("200000000000000100000001");
        var k = Assert.IsType<VideoEvent.Packet>(VideoStreamReader.Parse(key, n => new byte[n]));
        Assert.True(k.IsKeyFrame);
        Assert.False(k.IsConfig);
    }
}

public class DeviceListTests
{
    [Fact]
    public void ParsesDevicesWithSpacesInMdnsName()
    {
        // 实测 Titan 2 同时出现两个 mDNS 名，其中一个带「 (2)」
        const string output = """
            List of devices attached
            adb-9999999999999999999-hXy3z7 (2)._adb-tls-connect._tcp device product:Titan_2 model:Titan_2 device:Titan_2 transport_id:5
            adb-9999999999999999999-hXy3z7._adb-tls-connect._tcp device product:Titan_2 model:Titan_2 device:Titan_2 transport_id:4
            192.168.1.23:5555      unauthorized transport_id:6

            """;
        var list = Adb.ParseDevices(output);
        Assert.Equal(3, list.Count);
        Assert.Equal("adb-9999999999999999999-hXy3z7 (2)._adb-tls-connect._tcp", list[0].Serial);
        Assert.Equal("Titan_2", list[0].Model);
        Assert.True(list[0].IsWireless && list[0].IsReady);
        Assert.Equal("unauthorized", list[2].State);

        var merged = DeviceMonitor.Deduplicate(list);
        Assert.Equal(2, merged.Count);
        Assert.Equal("adb-9999999999999999999-hXy3z7._adb-tls-connect._tcp", merged[0].Serial);
    }
}
