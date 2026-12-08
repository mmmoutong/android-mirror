using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AndroidMirror;

/// <summary>少量 Win32 / COM 互操作。</summary>
internal static unsafe partial class Win32
{
    public static IntPtr Hwnd(Window window) => WinRT.Interop.WindowNative.GetWindowHandle(window);

    /// <summary>窗口所在显示器的缩放比（XamlRoot 还没准备好时用）。</summary>
    public static double ScaleFor(Window window)
    {
        var dpi = GetDpiForWindow(Hwnd(window));
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetClipboardSequenceNumber();

    /// <summary>
    /// 把 DXGI 交换链交给 SwapChainPanel（ISwapChainPanelNative::SetSwapChain）。
    /// 直接走 COM 虚表，不依赖额外的互操作包。
    /// </summary>
    public static void SetSwapChain(SwapChainPanel panel, IntPtr swapChain)
    {
        var unknown = WinRT.MarshalInspectable<object>.FromManaged(panel); // 已 AddRef
        try
        {
            var iid = new Guid("63aad0b8-7c24-40ff-85a8-640d944cc325"); // Microsoft.UI.Xaml 的 ISwapChainPanelNative
            IntPtr native;
            var queryInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)unknown)[0];
            Marshal.ThrowExceptionForHR(queryInterface(unknown, &iid, &native));
            try
            {
                var setSwapChain = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)native)[3];
                Marshal.ThrowExceptionForHR(setSwapChain(native, swapChain));
            }
            finally
            {
                Marshal.Release(native);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }
}

/// <summary>
/// 窗口子类化：完全镜像模式下拖动边框时保持画面比例（WM_SIZING）。
/// </summary>
internal sealed partial class WindowSizing
{
    private const uint WM_SIZING = 0x0214;
    private const int WMSZ_LEFT = 1, WMSZ_TOP = 3, WMSZ_TOPLEFT = 4, WMSZ_TOPRIGHT = 5, WMSZ_BOTTOM = 6, WMSZ_BOTTOMLEFT = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    private readonly SubclassProc _proc; // 必须一直引用，防止被回收

    /// <summary>画面宽高比；返回 null 表示不限制。</summary>
    public Func<double?> VideoAspect { get; init; } = () => null;
    /// <summary>不参与比例的标题栏高度（像素）。</summary>
    public Func<int> ChromeHeight { get; init; } = () => 0;

    public WindowSizing(IntPtr hwnd)
    {
        _proc = Proc;
        SetWindowSubclass(hwnd, _proc, 1, 0);
    }

    private IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == WM_SIZING && VideoAspect() is double aspect && aspect > 0)
        {
            var r = Marshal.PtrToStructure<RECT>(lParam);
            GetWindowRect(hwnd, out var wr);
            GetClientRect(hwnd, out var cr);
            var frameW = (wr.Right - wr.Left) - (cr.Right - cr.Left);
            var frameH = (wr.Bottom - wr.Top) - (cr.Bottom - cr.Top) + ChromeHeight();
            var w = r.Right - r.Left - frameW;
            var h = r.Bottom - r.Top - frameH;
            var edge = (int)wParam;
            // 拖上下边改宽度，其余按宽度算高度
            if (edge is WMSZ_TOP or WMSZ_BOTTOM) w = (int)Math.Round(h * aspect);
            else h = (int)Math.Round(w / aspect);
            var newW = w + frameW;
            var newH = h + frameH;
            if (edge is WMSZ_LEFT or WMSZ_TOPLEFT or WMSZ_BOTTOMLEFT) r.Left = r.Right - newW; else r.Right = r.Left + newW;
            if (edge is WMSZ_TOP or WMSZ_TOPLEFT or WMSZ_TOPRIGHT) r.Top = r.Bottom - newH; else r.Bottom = r.Top + newH;
            Marshal.StructureToPtr(r, lParam, false);
            return 1;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }
}
