using System.Numerics;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace AndroidMirror.Media;

/// <summary>
/// 把解码后的画面画进窗口里的 SwapChainPanel。一个窗口一个，跨会话复用。
/// - 硬件解码帧（D3D11 纹理数组里的一片）直接交给 ID3D11VideoProcessor 做颜色转换和缩放，零拷贝；
/// - 软件解码帧先转成 BGRA 上传，再走同一个 VideoProcessor。
/// 解码线程调用 <see cref="Present"/>；界面线程调用 <see cref="Resize"/>、<see cref="Redraw"/>。
/// </summary>
public sealed unsafe class VideoPresenter : IDisposable
{
    public ID3D11Device Device { get; }
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VideoDevice _videoDevice;
    private readonly ID3D11VideoContext1 _videoContext;
    private readonly object _gate = new();

    private IDXGISwapChain1? _swapChain;
    private uint _outWidth = 1, _outHeight = 1;

    private ID3D11VideoProcessorEnumerator? _enumerator;
    private ID3D11VideoProcessor? _processor;
    private uint _procInWidth, _procInHeight;

    private ID3D11Texture2D? _uploadTexture;   // 软件解码用的 BGRA 纹理
    private uint _uploadWidth, _uploadHeight;
    private SwsContext* _sws;

    private AVFrame* _last;                    // 最近一帧（窗口缩放后重画用）
    private AVBufferRef* _hwDevice;

    /// <summary>画面尺寸（像素）</summary>
    public (int Width, int Height) FrameSize { get; private set; }

    public VideoPresenter()
    {
        D3D11.D3D11CreateDevice(null, DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out var device, out var context).CheckError();
        Device = device!;
        _context = context!;
        // 解码（FFmpeg）、绘制、界面线程缩放会同时用到设备
        using (var mt = Device.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        using (var dxgi = Device.QueryInterface<IDXGIDevice1>()) dxgi.MaximumFrameLatency = 1;
        _videoDevice = Device.QueryInterface<ID3D11VideoDevice>();
        _videoContext = _context.QueryInterface<ID3D11VideoContext1>();
        _last = ffmpeg.av_frame_alloc();
    }

    /// <summary>
    /// 给 FFmpeg 用的 D3D11VA 硬件设备（基于本窗口的 D3D 设备，解码出的纹理可以直接画）。
    /// 创建失败时返回 null，解码器会改用软件解码。调用方用完要 av_buffer_unref。
    /// </summary>
    public AVBufferRef* CreateHardwareDeviceRef()
    {
        lock (_gate)
        {
            if (_hwDevice == null)
            {
                var hw = ffmpeg.av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
                if (hw == null) return null;
                // AVD3D11VADeviceContext 的第一个字段是 ID3D11Device*，其余字段留空由 FFmpeg 补全
                var hwctx = (IntPtr*)((AVHWDeviceContext*)hw->data)->hwctx;
                Marshal.AddRef(Device.NativePointer); // FFmpeg 释放时会 Release
                hwctx[0] = Device.NativePointer;
                if (ffmpeg.av_hwdevice_ctx_init(hw) < 0)
                {
                    ffmpeg.av_buffer_unref(&hw);
                    return null;
                }
                _hwDevice = hw;
            }
            return ffmpeg.av_buffer_ref(_hwDevice);
        }
    }

    /// <summary>创建交换链，返回原生指针（交给 SwapChainPanel）。在界面线程调用一次。</summary>
    public IntPtr CreateSwapChain(int width, int height)
    {
        lock (_gate)
        {
            _outWidth = (uint)Math.Max(1, width);
            _outHeight = (uint)Math.Max(1, height);
            using var dxgiDevice = Device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();
            using var factory = adapter.GetParent<IDXGIFactory2>();
            var desc = new SwapChainDescription1
            {
                Width = _outWidth,
                Height = _outHeight,
                Format = Format.B8G8R8A8_UNorm,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Ignore,
            };
            _swapChain = factory.CreateSwapChainForComposition(Device, desc);
            return _swapChain.NativePointer;
        }
    }

    /// <summary>窗口画面区域变化（像素尺寸 + 缩放比）。在界面线程调用。</summary>
    public void Resize(int width, int height, float scaleX, float scaleY)
    {
        lock (_gate)
        {
            if (_swapChain == null) return;
            var w = (uint)Math.Max(1, width);
            var h = (uint)Math.Max(1, height);
            if (w != _outWidth || h != _outHeight)
            {
                _outWidth = w;
                _outHeight = h;
                _swapChain.ResizeBuffers(2, w, h, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
            }
            // 交换链按像素绘制，SwapChainPanel 按 DIP 摆放：用反向缩放抵消
            using var sc2 = _swapChain.QueryInterface<IDXGISwapChain2>();
            sc2.MatrixTransform = Matrix3x2.CreateScale(1f / scaleX, 1f / scaleY);
            if (_last->buf[0] != null) Draw(_last);
        }
    }

    /// <summary>重画最近一帧。</summary>
    public void Redraw()
    {
        lock (_gate)
        {
            if (_last->buf[0] != null) Draw(_last);
        }
    }

    /// <summary>丢弃最近一帧（会话结束时）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            ffmpeg.av_frame_unref(_last);
            FrameSize = (0, 0);
        }
    }

    /// <summary>显示一帧（解码线程调用）。</summary>
    public void Present(AVFrame* frame)
    {
        lock (_gate)
        {
            ffmpeg.av_frame_unref(_last);
            ffmpeg.av_frame_ref(_last, frame);
            FrameSize = (frame->width, frame->height);
            Draw(_last);
        }
    }

    private void Draw(AVFrame* frame)
    {
        if (_swapChain == null) return;
        var width = (uint)frame->width;
        var height = (uint)frame->height;
        if (width == 0 || height == 0) return;

        EnsureProcessor(width, height);
        if (_processor == null || _enumerator == null) return;

        ID3D11Texture2D input;
        var ownsInput = false;
        uint slice;
        ColorSpaceType inputSpace;
        if ((AVPixelFormat)frame->format == AVPixelFormat.AV_PIX_FMT_D3D11)
        {
            // data[0] = ID3D11Texture2D*，data[1] = 纹理数组下标
            var texture = (IntPtr)frame->data[0];
            Marshal.AddRef(texture);
            input = new ID3D11Texture2D(texture);
            ownsInput = true;
            slice = (uint)(nint)frame->data[1];
            inputSpace = YuvColorSpace(frame);
        }
        else
        {
            input = UploadSoftwareFrame(frame);
            slice = 0;
            inputSpace = ColorSpaceType.RgbFullG22NoneP709;
        }

        try
        {
            var inputDesc = new VideoProcessorInputViewDescription
            {
                FourCC = 0,
                ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = slice },
            };
            using var inputView = _videoDevice.CreateVideoProcessorInputView(input, _enumerator, inputDesc);

            using var backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            var outputDesc = new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 },
            };
            using var outputView = _videoDevice.CreateVideoProcessorOutputView(backBuffer, _enumerator, outputDesc);

            // 等比缩放居中，四周留黑
            var dest = FitRect(width, height, _outWidth, _outHeight);
            _videoContext.VideoProcessorSetStreamFrameFormat(_processor, 0, VideoFrameFormat.Progressive);
            _videoContext.VideoProcessorSetStreamSourceRect(_processor, 0, true, new RawRect(0, 0, (int)width, (int)height));
            _videoContext.VideoProcessorSetStreamDestRect(_processor, 0, true, dest);
            _videoContext.VideoProcessorSetOutputTargetRect(_processor, true, new RawRect(0, 0, (int)_outWidth, (int)_outHeight));
            _videoContext.VideoProcessorSetStreamColorSpace1(_processor, 0, inputSpace);
            _videoContext.VideoProcessorSetOutputColorSpace1(_processor, ColorSpaceType.RgbFullG22NoneP709);

            var stream = new VideoProcessorStream { Enable = true, InputSurface = inputView };
            _videoContext.VideoProcessorBlt(_processor, outputView, 0, 1, [stream]).CheckError();
            _swapChain.Present(0, PresentFlags.None);
        }
        finally
        {
            if (ownsInput) input.Dispose();
        }
    }

    private void EnsureProcessor(uint width, uint height)
    {
        if (_processor != null && width == _procInWidth && height == _procInHeight) return;
        _processor?.Dispose();
        _enumerator?.Dispose();
        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputWidth = width,
            InputHeight = height,
            OutputWidth = width,
            OutputHeight = height,
            Usage = VideoUsage.PlaybackNormal,
        };
        _enumerator = _videoDevice.CreateVideoProcessorEnumerator(content);
        _processor = _videoDevice.CreateVideoProcessor(_enumerator, 0);
        _procInWidth = width;
        _procInHeight = height;
    }

    private ID3D11Texture2D UploadSoftwareFrame(AVFrame* frame)
    {
        var width = (uint)frame->width;
        var height = (uint)frame->height;
        if (_uploadTexture == null || _uploadWidth != width || _uploadHeight != height)
        {
            _uploadTexture?.Dispose();
            _uploadTexture = Device.CreateTexture2D(new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.Write,
            });
            _uploadWidth = width;
            _uploadHeight = height;
        }

        _sws = ffmpeg.sws_getCachedContext(_sws, frame->width, frame->height, (AVPixelFormat)frame->format,
            frame->width, frame->height, AVPixelFormat.AV_PIX_FMT_BGRA, ffmpeg.SWS_BILINEAR, null, null, null);
        var mapped = _context.Map(_uploadTexture, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var dst = new byte*[] { (byte*)mapped.DataPointer, null, null, null };
            var dstStride = new[] { (int)mapped.RowPitch, 0, 0, 0 };
            ffmpeg.sws_scale(_sws, frame->data.ToArray(), frame->linesize.ToArray(), 0, frame->height, dst, dstStride);
        }
        finally
        {
            _context.Unmap(_uploadTexture, 0);
        }
        return _uploadTexture;
    }

    private static ColorSpaceType YuvColorSpace(AVFrame* frame)
    {
        var full = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG;
        var bt709 = frame->colorspace == AVColorSpace.AVCOL_SPC_BT709;
        return (full, bt709) switch
        {
            (false, true) => ColorSpaceType.YcbcrStudioG22LeftP709,
            (false, false) => ColorSpaceType.YcbcrStudioG22LeftP601,
            (true, true) => ColorSpaceType.YcbcrFullG22NoneP709X601,
            (true, false) => ColorSpaceType.YcbcrFullG22LeftP601,
        };
    }

    /// <summary>把 w×h 等比放进 boxW×boxH，居中。</summary>
    public static RawRect FitRect(uint w, uint h, uint boxW, uint boxH)
    {
        var scale = Math.Min((double)boxW / w, (double)boxH / h);
        var dw = (int)Math.Round(w * scale);
        var dh = (int)Math.Round(h * scale);
        var x = ((int)boxW - dw) / 2;
        var y = ((int)boxH - dh) / 2;
        return new RawRect(x, y, x + dw, y + dh);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            var last = _last;
            ffmpeg.av_frame_free(&last);
            _last = null;
            if (_hwDevice != null)
            {
                var hw = _hwDevice;
                ffmpeg.av_buffer_unref(&hw);
                _hwDevice = null;
            }
            if (_sws != null) { ffmpeg.sws_freeContext(_sws); _sws = null; }
            _uploadTexture?.Dispose();
            _processor?.Dispose();
            _enumerator?.Dispose();
            _swapChain?.Dispose();
            _videoContext.Dispose();
            _videoDevice.Dispose();
            _context.Dispose();
            Device.Dispose();
        }
    }
}
