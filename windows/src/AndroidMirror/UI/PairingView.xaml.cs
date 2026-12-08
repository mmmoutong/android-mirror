using AndroidMirror.Device;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace AndroidMirror.UI;

/// <summary>
/// 无线配对：二维码（手机「使用二维码配对设备」扫描）+ 配对码备选。
/// 显示时调用 <see cref="Start"/>，隐藏时调用 <see cref="Stop"/>（停止 mDNS 轮询）。
/// </summary>
public sealed partial class PairingView : UserControl
{
    private Pairing? _pairing;
    private DispatcherTimer? _addressPoll;

    public PairingView()
    {
        InitializeComponent();
    }

    public async void Start()
    {
        Stop();
        var pairing = new Pairing();
        _pairing = pairing;
        pairing.Paired += address => ShowMessage($"配对成功（{address}），正在连接…", InfoBarSeverity.Success);
        pairing.Failed += message => ShowMessage($"配对失败：{message}。请在手机上重新扫码。", InfoBarSeverity.Error);
        Message.IsOpen = false;

        var png = pairing.QrPng();
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        if (_pairing == pairing) QrImage.Source = image;
        pairing.Start();
    }

    public void Stop()
    {
        _pairing?.Stop();
        _pairing = null;
        _addressPoll?.Stop();
        _addressPoll = null;
    }

    private void ShowMessage(string text, InfoBarSeverity severity)
    {
        Message.Message = text;
        Message.Severity = severity;
        Message.IsOpen = true;
    }

    /// <summary>展开配对码区域时，自动填写局域网里正在等待配对的手机地址。</summary>
    private void CodeExpander_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        _addressPoll?.Stop();
        _addressPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _addressPoll.Tick += async (_, _) =>
        {
            if (AddressBox.Text.Length > 0) return;
            var found = await Task.Run(Pairing.FindPairingAddress);
            if (found != null && AddressBox.Text.Length == 0) AddressBox.Text = found;
        };
        _addressPoll.Start();
    }

    private async void PairButton_Click(object sender, RoutedEventArgs e)
    {
        var address = AddressBox.Text.Trim();
        var code = CodeBox.Text.Trim();
        if (address.Length == 0 || code.Length == 0)
        {
            ShowMessage("请填写 IP 地址和端口，以及 6 位配对码。", InfoBarSeverity.Warning);
            return;
        }
        PairButton.IsEnabled = false;
        try
        {
            await Task.Run(() => Pairing.Pair(address, code));
            ShowMessage($"配对成功（{address}），正在连接…", InfoBarSeverity.Success);
            CodeBox.Text = "";
        }
        catch (Exception ex)
        {
            ShowMessage($"配对失败：{ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            PairButton.IsEnabled = true;
        }
    }
}
