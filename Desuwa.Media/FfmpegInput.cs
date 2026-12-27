using System.Diagnostics;
using System.Runtime.InteropServices;
using Desuwa.Graphics;
using FFmpeg.AutoGen;
using static Desuwa.Media.FfmpegRuntime;

namespace Desuwa.Media;

internal enum MediaSample { End, Video, Audio }

// Single-worker demuxer. Frame is valid until Read, unless retained by its consumer.
internal sealed unsafe class FfmpegInput : IDisposable {
    const string Containers = "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,asf,mpeg,mpegts,flv,ogg,mxf,ivf,m4v";
    static readonly AVIOInterruptCB_callback Interrupt = static opaque =>
        ((Func<bool>)GCHandle.FromIntPtr((nint)opaque).Target!)() ? 1 : 0;
    static readonly AVCodecContext_get_format ChooseHardware = static (context, formats) => {
        for (var p = formats; *p != AVPixelFormat.AV_PIX_FMT_NONE; p++)
            if (*p == AVPixelFormat.AV_PIX_FMT_D3D11)
                return *p;
        return ffmpeg.avcodec_default_get_format(context, formats);
    };

    static readonly AVCodecContext_get_format RequireHardware = static (_, formats) => {
        for (var p = formats; *p != AVPixelFormat.AV_PIX_FMT_NONE; p++)
            if (*p == AVPixelFormat.AV_PIX_FMT_D3D11)
                return *p;
        return AVPixelFormat.AV_PIX_FMT_NONE;
    };

    AVFormatContext* _format;
    AVStream* _videoTrack, _audioTrack;
    AVCodecContext* _video, _audio, _receiving;
    AVPacket* _packet;
    Vp9AlphaDecoder? _alpha;
    internal AVFrame* Mask => _alpha == null ? null : _alpha.Frame;
    AVFrame* _frame;
    GCHandle _interrupt;
    double _origin, _videoTime, _audioTime, _frameStep;
    bool _inputEnded, _videoFlushed, _audioFlushed;

    internal AVFrame* Frame => _frame;
    internal double Time { get; private set; }
    internal double Duration { get; private set; }
    internal double VideoEnd => _videoTime;
    internal int Rotation { get; private set; }
    internal bool WebAlpha { get; private set; }
    internal bool HasAudio => _audio != null;
    internal int Width => _video->width;
    internal int Height => _video->height;
    internal bool HardwareRequested => _video->hw_device_ctx != null;

    internal FfmpegInput(string path, nint device, bool audio, bool disableAlpha, Func<bool> cancelled) {
        EnsureLoaded();
        try {
            Open(path, device, audio, disableAlpha, cancelled);
        } catch {
            Dispose();
            throw;
        }
    }

    void Open(string path, nint device, bool audio, bool disableAlpha, Func<bool> cancelled) {
        path = Path.GetFullPath(path);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(path))
            throw new FileNotFoundException("找不到本地视频文件。", path);
        _interrupt = GCHandle.Alloc(cancelled);
        _format = ffmpeg.avformat_alloc_context();
        if (_format == null)
            throw new OutOfMemoryException();
        _format->interrupt_callback = new() { callback = Interrupt, opaque = (void*)GCHandle.ToIntPtr(_interrupt) };
        AVDictionary* options = null;
        try {
            Check(ffmpeg.av_dict_set(&options, "format_whitelist", Containers, 0), "设置视频格式");
            Check(ffmpeg.av_dict_set(&options, "protocol_whitelist", "file", 0), "设置视频来源");
            var format = _format;
            int opened = ffmpeg.avformat_open_input(&format, path, null, &options);
            _format = format;
            Check(opened, "打开视频");
        } finally {
            ffmpeg.av_dict_free(&options);
        }

        Check(ffmpeg.avformat_find_stream_info(_format, null), "读取视频轨道");
        AVCodec* decoder = null;
        int selected = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &decoder, 0);
        if (selected < 0 || (_format->streams[selected]->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) != 0)
            throw new InvalidDataException("文件中没有可播放的视频轨道。");
        _videoTrack = _format->streams[selected];
        var videoParams = _videoTrack->codecpar;
        var tag = ffmpeg.av_dict_get(_videoTrack->metadata, "alpha_mode", null, 0);
        WebAlpha = !disableAlpha && tag != null && Marshal.PtrToStringUTF8((nint)tag->value) == "1"
            && videoParams->codec_id is AVCodecID.AV_CODEC_ID_VP8 or AVCodecID.AV_CODEC_ID_VP9;
        bool dualHardware = WebAlpha && device != 0 && videoParams->codec_id == AVCodecID.AV_CODEC_ID_VP9;
        if (WebAlpha && !dualHardware) {
            decoder = ffmpeg.avcodec_find_decoder_by_name(videoParams->codec_id == AVCodecID.AV_CODEC_ID_VP9 ? "libvpx-vp9" : "libvpx");
            if (decoder == null)
                throw new NotSupportedException("透明 WebM 需要启用 libvpx 的 FFmpeg 构建。");
            device = 0;
        }
        if (!dualHardware && videoParams->format >= 0 && ffmpeg.av_pix_fmt_desc_get((AVPixelFormat)videoParams->format) is var desc
            && desc != null && (desc->flags & ffmpeg.AV_PIX_FMT_FLAG_ALPHA) != 0)
            device = 0;
        _video = OpenCodec(_videoTrack, decoder, device, dualHardware);
        if (dualHardware)
            _alpha = new(OpenCodec(_videoTrack, decoder, device, true));
        if (audio) {
            var index = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, selected, &decoder, 0);
            if (index >= 0) {
                _audioTrack = _format->streams[index];
                _audio = OpenCodec(_audioTrack, decoder, 0);
            }
        }
        _origin = _format->start_time != ffmpeg.AV_NOPTS_VALUE
            ? (double)_format->start_time / ffmpeg.AV_TIME_BASE
            : _videoTrack->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : Seconds(_videoTrack->start_time, _videoTrack);
        Duration = _format->duration > 0 ? (double)_format->duration / ffmpeg.AV_TIME_BASE
            : _videoTrack->duration > 0 ? Seconds(_videoTrack->duration, _videoTrack) : 0;
        var rotation = ffmpeg.av_packet_side_data_get(videoParams->coded_side_data,
            videoParams->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX);
        if (rotation != null && rotation->size >= 9 * sizeof(int)) {
            double angle = -ffmpeg.av_display_rotation_get(*(int_array9*)rotation->data);
            if (double.IsFinite(angle))
                Rotation = ((int)Math.Round(angle / 90) % 4 + 4) % 4 * 90;
        }
        var fps = ffmpeg.av_guess_frame_rate(_format, _videoTrack, null);
        _frameStep = fps.num > 0 && fps.den > 0 ? (double)fps.den / fps.num : 1d / 30;
        _packet = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();
        if (_packet == null || _frame == null)
            throw new OutOfMemoryException();
    }

    static AVCodecContext* OpenCodec(AVStream* track, AVCodec* decoder, nint device, bool requireHardware = false) {
        var context = ffmpeg.avcodec_alloc_context3(decoder);
        if (context == null)
            throw new OutOfMemoryException();
        try {
            Check(ffmpeg.avcodec_parameters_to_context(context, track->codecpar), "读取解码参数");
            context->pkt_timebase = track->time_base;
            // Keep precise SPS cropping even when the visible origin is unaligned.
            if (track->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
                context->flags |= ffmpeg.AV_CODEC_FLAG_UNALIGNED;
            if (device != 0 && TryHardware(decoder, device) is var hardware && hardware != null) {
                context->hw_device_ctx = hardware;
                context->get_format = requireHardware ? RequireHardware : ChooseHardware;
                if (requireHardware)
                    context->thread_count = 1;
                context->extra_hw_frames = 6;
            }
            int status = ffmpeg.avcodec_open2(context, decoder, null);
            if (requireHardware && (status < 0 || context->hw_device_ctx == null))
                throw new GpuException("VP9 WebM 透明视频的 D3D11VA 解码器不可用。");
            Check(status, "初始化解码器");
            return context;
        } catch {
            ffmpeg.avcodec_free_context(&context);
            throw;
        }
    }

    static AVBufferRef* TryHardware(AVCodec* codec, nint device) {
        const int hardwareDeviceContext = 1; // AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX
        for (int i = 0; ; i++) {
            var config = ffmpeg.avcodec_get_hw_config(codec, i);
            if (config == null)
                return null;
            if (config->pix_fmt != AVPixelFormat.AV_PIX_FMT_D3D11 || (config->methods & hardwareDeviceContext) == 0)
                continue;
            var hardware = ffmpeg.av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
            if (hardware == null)
                return null;
            var d3d = (AVD3D11VADeviceContext*)((AVHWDeviceContext*)hardware->data)->hwctx;
            Marshal.AddRef(device);
            d3d->device = (ID3D11Device*)device;
            int status = ffmpeg.av_hwdevice_ctx_init(hardware);
            if (status >= 0)
                return hardware;
            ffmpeg.av_buffer_unref(&hardware);
            Trace.TraceWarning("FFmpeg D3D11VA device initialization failed: {0}", status);
            return null;
        }
    }

    static double Seconds(long timestamp, AVStream* track) =>
        (double)timestamp * track->time_base.num / track->time_base.den;

    internal double SampleAspect(AVFrame* frame) {
        var ratio = ffmpeg.av_guess_sample_aspect_ratio(_format, _videoTrack, frame);
        return ratio.num > 0 && ratio.den > 0 ? (double)ratio.num / ratio.den : 1;
    }

    internal MediaSample Read() {
        ffmpeg.av_frame_unref(_frame);
        _alpha?.ReleaseFrame();
        while (true) {
            if (_receiving != null) {
                int status = ffmpeg.avcodec_receive_frame(_receiving, _frame);
                if (status >= 0) {
                    bool video = _receiving == _video;
                    if (video && _alpha != null)
                        _alpha.Match(_frame);
                    var track = video ? _videoTrack : _audioTrack;
                    ref double next = ref (video ? ref _videoTime : ref _audioTime);
                    Time = _frame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE
                        ? next : Math.Max(0, Seconds(_frame->best_effort_timestamp, track) - _origin);
                    next = Time + (video
                        ? _frame->duration > 0 ? Seconds(_frame->duration, track) : _frameStep
                        : (double)_frame->nb_samples / _frame->sample_rate);
                    return video ? MediaSample.Video : MediaSample.Audio;
                }
                if (status != ffmpeg.AVERROR_EOF && status != ffmpeg.AVERROR(ffmpeg.EAGAIN))
                    CheckDecode(status, _receiving, "解码媒体帧");
                _receiving = null;
            }
            if (!_inputEnded) {
                int status = ffmpeg.av_read_frame(_format, _packet);
                if (status == ffmpeg.AVERROR_EOF) {
                    _inputEnded = true;
                    continue;
                }
                Check(status, "读取媒体数据");
                try {
                    _receiving = _packet->stream_index == _videoTrack->index ? _video
                        : _audioTrack != null && _packet->stream_index == _audioTrack->index ? _audio : null;
                    if (_receiving != null) {
                        if (_receiving == _video)
                            _alpha?.Send(_packet);
                        CheckDecode(ffmpeg.avcodec_send_packet(_receiving, _packet), _receiving, "提交媒体数据");
                    }
                } finally {
                    ffmpeg.av_packet_unref(_packet);
                }
            } else if (!_videoFlushed) {
                _videoFlushed = true;
                _alpha?.Flush();
                Flush(_video);
            } else if (_audio != null && !_audioFlushed) {
                _audioFlushed = true;
                Flush(_audio);
            } else {
                return MediaSample.End;
            }
        }
    }

    void CheckDecode(int status, AVCodecContext* context, string operation) {
        const int ioError = 5; // EIO
        if (context == _video && HardwareRequested &&
            (_alpha != null && status < 0 || status == ffmpeg.AVERROR_EXTERNAL || status == ffmpeg.AVERROR(ioError)))
            throw new GpuException($"{operation}：D3D11VA（{status}）。");
        Check(status, operation);
    }

    void Flush(AVCodecContext* codec) {
        int status = ffmpeg.avcodec_send_packet(codec, null);
        if (status != ffmpeg.AVERROR_EOF)
            CheckDecode(status, codec, "完成媒体解码");
        _receiving = codec;
    }

    internal bool TrySeek(double seconds, bool videoKeyframe = false) {
        double ticksPerSecond = videoKeyframe ? (double)_videoTrack->time_base.den / _videoTrack->time_base.num : ffmpeg.AV_TIME_BASE;
        double ticks = (seconds + _origin) * ticksPerSecond;
        long target = (long)(videoKeyframe ? Math.Floor(ticks) : Math.Round(ticks));
        int stream = videoKeyframe ? _videoTrack->index : -1;
        if (ffmpeg.av_seek_frame(_format, stream, target, ffmpeg.AVSEEK_FLAG_BACKWARD) < 0)
            return false;
        ffmpeg.avcodec_flush_buffers(_video);
        _alpha?.Reset();
        if (_audio != null)
            ffmpeg.avcodec_flush_buffers(_audio);
        ffmpeg.av_frame_unref(_frame);
        _receiving = null;
        _inputEnded = _videoFlushed = _audioFlushed = false;
        _videoTime = _audioTime = seconds;
        return true;
    }

    public void Dispose() {
        _alpha?.Dispose();
        fixed (AVFrame** frame = &_frame) ffmpeg.av_frame_free(frame);
        fixed (AVPacket** packet = &_packet) ffmpeg.av_packet_free(packet);
        fixed (AVCodecContext** video = &_video, audio = &_audio) {
            ffmpeg.avcodec_free_context(video);
            ffmpeg.avcodec_free_context(audio);
        }
        fixed (AVFormatContext** format = &_format) ffmpeg.avformat_close_input(format);
        if (_interrupt.IsAllocated)
            _interrupt.Free();
    }
}
