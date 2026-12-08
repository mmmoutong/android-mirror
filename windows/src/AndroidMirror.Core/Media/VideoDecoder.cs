using System.Diagnostics;
using System.Runtime.InteropServices;
using AndroidMirror.Settings;
using FFmpeg.AutoGen.Abstractions;
using FFmpeg.AutoGen.Bindings.DynamicallyLoaded;

namespace AndroidMirror.Media;

/// <summary>
/// 一次会话的视频解码（FFmpeg）。优先 D3D11VA 硬件解码，失败时退回软件解码。
/// 在视频线程上调用 <see cref="Decode"/>，解出的帧直接交给 <see cref="VideoPresenter"/>。
/// </summary>
public sealed unsafe class VideoDecoder : IDisposable
{
    private static bool _loaded;
    private static readonly object LoadLock = new();

    /// <summary>加载 App 目录 ffmpeg\ 下的 FFmpeg DLL（只做一次）。</summary>
    public static void EnsureLoaded()
    {
        lock (LoadLock)
        {
            if (_loaded) return;
            DynamicallyLoadedBindings.LibrariesPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            DynamicallyLoadedBindings.Initialize();
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
            _loaded = true;
        }
    }

    /// <summary>解码出错（需要关键帧）时触发，会话应发送 RESET_VIDEO。</summary>
    public event Action? NeedKeyFrame;

    public bool IsHardware { get; }

    private readonly VideoPresenter _presenter;
    private AVCodecContext* _ctx;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private byte[]? _pendingConfig;
    private int _errors;
    private readonly object _gate = new(); // Decode 在视频线程，Dispose 可能在界面线程

    // get_format 回调：委托必须一直被引用，防止被回收
    private static readonly AVCodecContext_get_format GetFormatCallback = GetFormat;

    public VideoDecoder(VideoCodec codec, VideoPresenter presenter)
    {
        EnsureLoaded();
        _presenter = presenter;
        var id = codec switch
        {
            VideoCodec.H264 => AVCodecID.AV_CODEC_ID_H264,
            VideoCodec.H265 => AVCodecID.AV_CODEC_ID_HEVC,
            _ => AVCodecID.AV_CODEC_ID_AV1,
        };
        var decoder = ffmpeg.avcodec_find_decoder(id);
        if (decoder == null) throw new InvalidOperationException($"FFmpeg 没有 {codec} 解码器");

        _ctx = ffmpeg.avcodec_alloc_context3(decoder);
        _ctx->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;

        var hw = presenter.CreateHardwareDeviceRef();
        if (hw != null)
        {
            _ctx->hw_device_ctx = hw; // 交给解码器，avcodec_free_context 时释放
            _ctx->get_format = GetFormatCallback;
            // 我们会多留一帧用于窗口缩放后重画，给解码池多留几张纹理
            _ctx->extra_hw_frames = 4;
            _ctx->thread_count = 1;
            IsHardware = true;
        }
        else
        {
            // 软件解码：只用分片多线程，不引入帧延迟
            _ctx->thread_count = Math.Clamp(Environment.ProcessorCount, 1, 8);
            _ctx->thread_type = ffmpeg.FF_THREAD_SLICE;
        }

        var ret = ffmpeg.avcodec_open2(_ctx, decoder, null);
        if (ret < 0) throw new InvalidOperationException($"打开解码器失败：{Error(ret)}");
        _packet = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();
    }

    private static AVPixelFormat GetFormat(AVCodecContext* ctx, AVPixelFormat* formats)
    {
        for (var p = formats; *p != AVPixelFormat.AV_PIX_FMT_NONE; p++)
            if (*p == AVPixelFormat.AV_PIX_FMT_D3D11) return *p;
        Debug.WriteLine("[video] 硬件解码不可用，改用软件解码");
        return ffmpeg.avcodec_default_get_format(ctx, formats);
    }

    /// <summary>解码一个视频包。配置包（SPS/PPS）先暂存，拼到下一个画面包前面一起送进解码器。</summary>
    public void Decode(byte[] data, bool isConfig, bool isKeyFrame, ulong pts)
    {
        lock (_gate)
        {
            if (_ctx != null) DecodeLocked(data, isConfig, isKeyFrame, pts);
        }
    }

    private void DecodeLocked(byte[] data, bool isConfig, bool isKeyFrame, ulong pts)
    {
        if (isConfig)
        {
            _pendingConfig = data;
            return;
        }
        if (_pendingConfig != null)
        {
            var merged = new byte[_pendingConfig.Length + data.Length];
            Buffer.BlockCopy(_pendingConfig, 0, merged, 0, _pendingConfig.Length);
            Buffer.BlockCopy(data, 0, merged, _pendingConfig.Length, data.Length);
            data = merged;
            _pendingConfig = null;
        }

        int ret;
        fixed (byte* p = data)
        {
            _packet->data = p;
            _packet->size = data.Length;
            _packet->pts = (long)pts;
            _packet->dts = (long)pts;
            _packet->flags = isKeyFrame ? ffmpeg.AV_PKT_FLAG_KEY : 0;
            // 数据不是引用计数的，FFmpeg 会自己拷贝一份
            ret = ffmpeg.avcodec_send_packet(_ctx, _packet);
            _packet->data = null;
            _packet->size = 0;
        }
        if (ret < 0)
        {
            Failed(ret);
            return;
        }

        while (true)
        {
            ret = ffmpeg.avcodec_receive_frame(_ctx, _frame);
            if (ret == ffmpeg.AVERROR(ffmpeg.EAGAIN) || ret == ffmpeg.AVERROR_EOF) break;
            if (ret < 0)
            {
                Failed(ret);
                break;
            }
            _errors = 0;
            _presenter.Present(_frame);
            ffmpeg.av_frame_unref(_frame);
        }
    }

    private void Failed(int ret)
    {
        Debug.WriteLine($"[video] 解码失败：{Error(ret)}");
        // 连续出错时请求关键帧
        if (++_errors % 5 == 1) NeedKeyFrame?.Invoke();
    }

    private static string Error(int code)
    {
        var buffer = stackalloc byte[256];
        ffmpeg.av_strerror(code, buffer, 256);
        return Marshal.PtrToStringAnsi((IntPtr)buffer) ?? code.ToString();
    }

    public void Dispose()
    {
        lock (_gate) DisposeLocked();
    }

    private void DisposeLocked()
    {
        if (_ctx != null)
        {
            var ctx = _ctx;
            ffmpeg.avcodec_free_context(&ctx);
            _ctx = null;
        }
        if (_packet != null)
        {
            var packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _packet = null;
        }
        if (_frame != null)
        {
            var frame = _frame;
            ffmpeg.av_frame_free(&frame);
            _frame = null;
        }
    }
}
