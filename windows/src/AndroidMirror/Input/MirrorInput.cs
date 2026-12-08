using AndroidMirror.Protocol;
using AndroidMirror.Settings;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace AndroidMirror.Input;

/// <summary>
/// 把鼠标、触摸、触控板、键盘、Windows 输入法和拖进来的文件转换成控制消息（对应 Mac 版 MirrorView）。
/// - 左键拖动 = 手指；右键 = 返回；中键 = 桌面；触摸屏多指直接对应多根手指
/// - 滚轮 = 滚动；Ctrl+滚轮 / 触控板捏合 = 双指缩放
/// - 文字经过不可见的 TextBox：Windows 输入法上屏后才发送，候选期间的按键交给输入法
/// </summary>
public sealed class MirrorInput
{
    public event Action<ControlMessage>? Send;
    /// <summary>输入法上屏或直接键入的文字</summary>
    public event Action<string>? TextInput;
    /// <summary>Ctrl+V：把电脑剪贴板粘贴到手机</summary>
    public event Action? PasteRequested;
    public event Action<IReadOnlyList<string>>? FilesDropped;
    public event Action? PointerActivity;
    public event Action? PointerLeft;
    public event Action? Typed;

    private readonly UIElement _surface;
    private readonly TextBox _sink;
    private readonly Func<(int W, int H)> _frameSize;
    private readonly Func<Rect> _contentRect;

    private bool _mouseDown;
    private readonly HashSet<uint> _touches = [];
    private bool _composing;

    // Ctrl+滚轮模拟双指捏合
    private Point _pinchCenter;
    private double _pinchDistance;
    private bool _pinching;
    private readonly DispatcherTimer _pinchEnd = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public MirrorInput(UIElement surface, TextBox sink, Func<(int W, int H)> frameSize, Func<Rect> contentRect)
    {
        _surface = surface;
        _sink = sink;
        _frameSize = frameSize;
        _contentRect = contentRect;

        surface.PointerPressed += OnPointerPressed;
        surface.PointerMoved += OnPointerMoved;
        surface.PointerReleased += OnPointerReleased;
        surface.PointerCanceled += OnPointerReleased;
        surface.PointerCaptureLost += OnPointerReleased;
        surface.PointerExited += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !_mouseDown) PointerLeft?.Invoke();
        };
        surface.PointerWheelChanged += OnPointerWheelChanged;
        surface.DragOver += OnDragOver;
        surface.Drop += OnDrop;

        sink.PreviewKeyDown += OnPreviewKeyDown;
        sink.TextCompositionStarted += (_, _) => _composing = true;
        sink.TextCompositionEnded += (_, _) =>
        {
            _composing = false;
            sink.DispatcherQueue.TryEnqueue(Flush);
        };
        sink.TextChanged += (_, _) =>
        {
            if (!_composing) Flush();
        };
        // TextBox 自带的剪切/复制/粘贴菜单和处理都不要
        sink.ContextFlyout = null;
        sink.SelectionFlyout = null;
        sink.Paste += (_, e) =>
        {
            e.Handled = true;
            PasteRequested?.Invoke();
        };

        _pinchEnd.Tick += (_, _) => EndPinch();
    }

    public void Focus() => _sink.Focus(FocusState.Programmatic);

    // MARK: - 坐标换算

    private Position? PositionFor(Point p)
    {
        var (fw, fh) = _frameSize();
        if (fw <= 0 || fh <= 0) return null;
        var r = _contentRect();
        var x = (p.X - r.X) / r.Width * fw;
        var y = (p.Y - r.Y) / r.Height * fh;
        return new Position((int)Math.Clamp(x, 0, fw - 1), (int)Math.Clamp(y, 0, fh - 1), (ushort)fw, (ushort)fh);
    }

    private void Touch(MotionAction action, Point at, ulong pointer)
    {
        if (PositionFor(at) is not { } pos) return;
        Send?.Invoke(new ControlMessage.InjectTouch(action, pointer, pos, action == MotionAction.Up ? 0f : 1f));
    }

    private static ulong TouchPointer(uint id) => id; // 触摸屏：每根手指用 Windows 的指针编号

    // MARK: - 鼠标 / 触摸

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus();
        var point = e.GetCurrentPoint(_surface);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            var props = point.Properties;
            if (props.IsRightButtonPressed) { PressKey(AKey.Back); e.Handled = true; return; }
            if (props.IsMiddleButtonPressed) { PressKey(AKey.Home); e.Handled = true; return; }
            if (!props.IsLeftButtonPressed) return;
            _mouseDown = true;
            _surface.CapturePointer(e.Pointer);
            Touch(MotionAction.Down, point.Position, ControlMessage.PointerFinger);
        }
        else
        {
            _touches.Add(e.Pointer.PointerId);
            _surface.CapturePointer(e.Pointer);
            Touch(MotionAction.Down, point.Position, TouchPointer(e.Pointer.PointerId));
        }
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_surface);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            PointerActivity?.Invoke();
            if (_mouseDown) Touch(MotionAction.Move, point.Position, ControlMessage.PointerFinger);
        }
        else if (_touches.Contains(e.Pointer.PointerId))
        {
            Touch(MotionAction.Move, point.Position, TouchPointer(e.Pointer.PointerId));
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_surface);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            if (!_mouseDown) return;
            _mouseDown = false;
            Touch(MotionAction.Up, point.Position, ControlMessage.PointerFinger);
        }
        else if (_touches.Remove(e.Pointer.PointerId))
        {
            Touch(MotionAction.Up, point.Position, TouchPointer(e.Pointer.PointerId));
        }
        _surface.ReleasePointerCapture(e.Pointer);
    }

    // MARK: - 滚轮 / 触控板

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_surface);
        var delta = point.Properties.MouseWheelDelta; // 一格 = 120；精确式触控板给更小的值
        if (delta == 0) return;
        e.Handled = true;

        if ((e.KeyModifiers & VirtualKeyModifiers.Control) != 0)
        {
            Pinch(point.Position, delta);
            return;
        }
        if (PositionFor(point.Position) is not { } pos) return;
        var amount = (float)(delta / 120.0 * AppSettings.Current.EffectiveScrollSpeed);
        var horizontal = point.Properties.IsHorizontalMouseWheel;
        Send?.Invoke(new ControlMessage.InjectScroll(pos, horizontal ? amount : 0, horizontal ? 0 : amount));
    }

    private void Pinch(Point at, int delta)
    {
        if (!_pinching)
        {
            var r = _contentRect();
            _pinchCenter = at;
            _pinchDistance = Math.Min(r.Width, r.Height) / 6;
            _pinching = true;
            PinchTouch(MotionAction.Down);
        }
        _pinchDistance = Math.Max(10, _pinchDistance * (1 + delta / 1200.0));
        PinchTouch(MotionAction.Move);
        _pinchEnd.Stop();
        _pinchEnd.Start();
    }

    private void EndPinch()
    {
        _pinchEnd.Stop();
        if (!_pinching) return;
        PinchTouch(MotionAction.Up);
        _pinching = false;
    }

    private void PinchTouch(MotionAction action)
    {
        var d = _pinchDistance;
        Touch(action, new Point(_pinchCenter.X - d, _pinchCenter.Y - d), ControlMessage.PointerFinger);
        Touch(action, new Point(_pinchCenter.X + d, _pinchCenter.Y + d), ControlMessage.PointerVirtualFinger);
    }

    // MARK: - 键盘

    public void PressKey(int key, uint meta = 0)
    {
        Send?.Invoke(new ControlMessage.InjectKeycode(KeyAction.Down, key, 0, meta));
        Send?.Invoke(new ControlMessage.InjectKeycode(KeyAction.Up, key, 0, meta));
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        Typed?.Invoke();
        // 输入法候选期间，回车、退格、方向键都交给输入法
        if (_composing || e.Key == VirtualKey.ProcessKey) return;
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        if (IsDown(VirtualKey.Menu)) return; // Alt 组合是窗口快捷键

        if (ctrl)
        {
            switch (e.Key)
            {
                case VirtualKey.C: PressKey(AKey.C, AKey.MetaCtrl); e.Handled = true; return;
                case VirtualKey.X: PressKey(AKey.X, AKey.MetaCtrl); e.Handled = true; return;
                case VirtualKey.V: PasteRequested?.Invoke(); e.Handled = true; return;
                case VirtualKey.A: PressKey(AKey.A, AKey.MetaCtrl); e.Handled = true; return;
                case VirtualKey.Z:
                    PressKey(AKey.Z, shift ? AKey.MetaCtrl | AKey.MetaShift : AKey.MetaCtrl);
                    e.Handled = true;
                    return;
                case VirtualKey.Y: PressKey(AKey.Z, AKey.MetaCtrl | AKey.MetaShift); e.Handled = true; return;
            }
        }

        int? key = e.Key switch
        {
            VirtualKey.Back => AKey.Del,
            VirtualKey.Delete => AKey.ForwardDel,
            VirtualKey.Enter => AKey.Enter,
            VirtualKey.Tab => AKey.Tab,
            VirtualKey.Escape => AKey.Back, // Esc = 返回
            VirtualKey.Left => AKey.DpadLeft,
            VirtualKey.Right => AKey.DpadRight,
            VirtualKey.Up => AKey.DpadUp,
            VirtualKey.Down => AKey.DpadDown,
            VirtualKey.Home => AKey.MoveHome,
            VirtualKey.End => AKey.MoveEnd,
            VirtualKey.PageUp => AKey.PageUp,
            VirtualKey.PageDown => AKey.PageDown,
            _ => null,
        };
        if (key is not { } k) return; // 普通字符走 TextChanged
        uint meta = 0;
        if (shift) meta |= AKey.MetaShift;
        if (ctrl) meta |= AKey.MetaCtrl; // Ctrl+方向键按词移动，Ctrl+退格删一个词
        PressKey(k, meta);
        e.Handled = true;
    }

    /// <summary>把 TextBox 里已上屏的文字发出去并清空。</summary>
    private void Flush()
    {
        if (_composing) return;
        var text = _sink.Text;
        if (text.Length == 0) return;
        _sink.Text = "";
        TextInput?.Invoke(text);
    }

    // MARK: - 拖文件

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "传到手机";
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        var paths = items.OfType<StorageFile>().Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (paths.Count > 0) FilesDropped?.Invoke(paths);
    }
}
