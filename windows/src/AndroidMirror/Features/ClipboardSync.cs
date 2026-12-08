using AndroidMirror.Protocol;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace AndroidMirror.Features;

/// <summary>
/// 双向剪贴板（对应 Mac 版 ClipboardSync）：
/// - 电脑复制 → 立即同步到手机（在手机界面里长按「粘贴」也能用）
/// - 手机复制 → scrcpy-server 推送过来 → 写入电脑剪贴板
/// 手机端在「由我们设置剪贴板」时不会回推，所以中文注入不会污染电脑剪贴板。
/// 用剪贴板序号轮询（0.5 秒），后台时也能同步。
/// </summary>
public sealed class ClipboardSync
{
    private readonly Action<ControlMessage> _send;
    private readonly DispatcherQueueTimer _timer;
    private uint _lastSequence;
    private ulong _sequence = 1;
    private bool _reading;

    public ClipboardSync(DispatcherQueue dispatcher, Action<ControlMessage> send)
    {
        _send = send;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(0.5);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Poll();
    }

    public void Start()
    {
        // 会话开始时先把电脑当前剪贴板同步过去
        _lastSequence = 0;
        _timer.Start();
        Poll();
    }

    public void Stop() => _timer.Stop();

    private async void Poll()
    {
        var seq = Win32.GetClipboardSequenceNumber();
        if (seq == _lastSequence || _reading) return;
        _lastSequence = seq;
        var text = await ReadTextAsync();
        if (!string.IsNullOrEmpty(text)) _send(new ControlMessage.SetClipboard(NextSequence(), text, Paste: false));
    }

    private async Task<string?> ReadTextAsync()
    {
        _reading = true;
        try
        {
            var content = Clipboard.GetContent();
            return content.Contains(StandardDataFormats.Text) ? await content.GetTextAsync() : null;
        }
        catch
        {
            return null; // 剪贴板被其他程序占用
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>手机剪贴板变化（界面线程调用）。返回电脑剪贴板是否被更新。</summary>
    public bool DeviceClipboardChanged(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush(); // App 退出后内容仍然保留
            _lastSequence = Win32.GetClipboardSequenceNumber(); // 不要再同步回手机
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Ctrl+V：把电脑剪贴板内容设到手机并粘贴</summary>
    public async void PasteComputerClipboard()
    {
        var text = await ReadTextAsync();
        if (string.IsNullOrEmpty(text)) return;
        _lastSequence = Win32.GetClipboardSequenceNumber();
        _send(new ControlMessage.SetClipboard(NextSequence(), text, Paste: true));
    }

    /// <summary>注入输入法上屏的非 ASCII 文字（借手机剪贴板粘贴；电脑剪贴板不受影响）</summary>
    public void InjectViaPaste(string text) => _send(new ControlMessage.SetClipboard(NextSequence(), text, Paste: true));

    private ulong NextSequence() => _sequence++;
}
