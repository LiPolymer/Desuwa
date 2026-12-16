using System.Buffers.Binary;
using Desuwa.Graphics;
using FFmpeg.AutoGen;

namespace Desuwa.Media;

// The VP9 mask is one independent compressed picture stream in Matroska's
// BlockAdditional (ID 1), sharing packet timestamps with the color stream.
internal sealed unsafe class Vp9AlphaDecoder : IDisposable {
    const int PendingLimit = 6;
    readonly Queue<nint> _pending = new(PendingLimit);
    AVCodecContext* _codec;
    AVPacket* _packet;
    AVFrame* _scratch, _frame;

    internal AVFrame* Frame => _frame;

    internal Vp9AlphaDecoder(AVCodecContext* codec) {
        _codec = codec;
        _packet = ffmpeg.av_packet_alloc();
        _scratch = ffmpeg.av_frame_alloc();
        if (_packet != null && _scratch != null)
            return;
        Dispose();
        throw new OutOfMemoryException();
    }

    internal void Send(AVPacket* color) {
        ulong size = 0;
        var data = ffmpeg.av_packet_get_side_data(color, AVPacketSideDataType.AV_PKT_DATA_MATROSKA_BLOCKADDITIONAL, &size);
        if (data == null || size <= 8 || BinaryPrimitives.ReadUInt64BigEndian(new ReadOnlySpan<byte>(data, 8)) != 1)
            throw new GpuException("VP9 解码包缺少可配对的透明通道。");
        int length = checked((int)size - 8);
        FfmpegRuntime.Check(ffmpeg.av_new_packet(_packet, length), "分配透明通道解码包");
        try {
            Buffer.MemoryCopy(data + 8, _packet->data, length, length);
            _packet->pts = color->pts;
            _packet->dts = color->dts;
            _packet->duration = color->duration;
            _packet->flags = color->flags;
            CheckDecode(ffmpeg.avcodec_send_packet(_codec, _packet));
        } finally {
            ffmpeg.av_packet_unref(_packet);
        }
        Receive();
    }

    void Receive() {
        while (true) {
            int status = ffmpeg.avcodec_receive_frame(_codec, _scratch);
            if (status == ffmpeg.AVERROR(ffmpeg.EAGAIN) || status == ffmpeg.AVERROR_EOF)
                return;
            CheckDecode(status);
            if (_pending.Count == PendingLimit)
                throw new GpuException("VP9 透明通道超出配对缓冲。");
            var frame = ffmpeg.av_frame_clone(_scratch);
            ffmpeg.av_frame_unref(_scratch);
            if (frame == null)
                throw new OutOfMemoryException();
            _pending.Enqueue((nint)frame);
        }
    }

    internal void Match(AVFrame* color) {
        if (!_pending.TryDequeue(out var item))
            throw new GpuException("VP9 色彩帧没有对应的透明帧。");
        _frame = (AVFrame*)item;
        if (_frame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE ||
            _frame->best_effort_timestamp != color->best_effort_timestamp ||
            _frame->format != (int)AVPixelFormat.AV_PIX_FMT_D3D11 ||
            color->format != (int)AVPixelFormat.AV_PIX_FMT_D3D11 ||
            ((AVHWFramesContext*)_frame->hw_frames_ctx->data)->sw_format != AVPixelFormat.AV_PIX_FMT_NV12 ||
            VisibleWidth(_frame) != VisibleWidth(color) || VisibleHeight(_frame) != VisibleHeight(color))
            throw new GpuException("VP9 色彩和透明帧无法在 D3D11VA 中配对。");
    }

    static long VisibleWidth(AVFrame* frame) => frame->width - checked((long)(frame->crop_left + frame->crop_right));
    static long VisibleHeight(AVFrame* frame) => frame->height - checked((long)(frame->crop_top + frame->crop_bottom));

    internal void Flush() {
        int status = ffmpeg.avcodec_send_packet(_codec, null);
        if (status != ffmpeg.AVERROR_EOF)
            CheckDecode(status);
        Receive();
    }

    internal void ReleaseFrame() {
        fixed (AVFrame** frame = &_frame)
            ffmpeg.av_frame_free(frame);
    }

    void ReleasePending() {
        ReleaseFrame();
        while (_pending.TryDequeue(out var item)) {
            var frame = (AVFrame*)item;
            ffmpeg.av_frame_free(&frame);
        }
    }

    internal void Reset() {
        ReleasePending();
        ffmpeg.avcodec_flush_buffers(_codec);
    }

    static void CheckDecode(int status) {
        if (status < 0)
            throw new GpuException($"无法硬解 VP9 透明通道（{status}）。");
    }

    public void Dispose() {
        ReleasePending();
        fixed (AVCodecContext** codec = &_codec) ffmpeg.avcodec_free_context(codec);
        fixed (AVPacket** packet = &_packet) ffmpeg.av_packet_free(packet);
        fixed (AVFrame** scratch = &_scratch) ffmpeg.av_frame_free(scratch);
    }
}
