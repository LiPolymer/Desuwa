using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Desuwa.Graphics;
using FFmpeg.AutoGen;
using SharpGen.Runtime;
using static Desuwa.Media.FfmpegRuntime;

namespace Desuwa.Media;

internal readonly record struct VideoPicture(int Width, int Height, int Rotation, bool Premultiply, bool OverwriteAlpha, string Decoder) {
    internal static unsafe VideoPicture Inspect(FfmpegInput input, AVFrame* frame, AVFrame* mask, bool disableAlpha) {
        var format = (AVPixelFormat)frame->format;
        bool hardware = format == AVPixelFormat.AV_PIX_FMT_D3D11;
        if (hardware)
            format = ((AVHWFramesContext*)frame->hw_frames_ctx->data)->sw_format;
        // Hardware frames can carry remaining left/top crop after decoding.
        int width = frame->width - checked((int)(frame->crop_left + frame->crop_right));
        int height = frame->height - checked((int)(frame->crop_top + frame->crop_bottom));
        var desc = ffmpeg.av_pix_fmt_desc_get(format);
        bool alpha = mask != null || desc != null && (desc->flags & ffmpeg.AV_PIX_FMT_FLAG_ALPHA) != 0;
        width = Math.Max(1, (int)Math.Round(width * input.SampleAspect(frame)));
        if (input.Rotation is 90 or 270)
            (width, height) = (height, width);
        string decoder = hardware ? mask != null ? "FFmpeg D3D11VA · VP9 色彩+Alpha" : "FFmpeg D3D11VA"
            : input.WebAlpha ? "FFmpeg libvpx · WebM Alpha（软件）" : "FFmpeg 软件";
        return new(width, height, input.Rotation, alpha && !disableAlpha, alpha && disableAlpha, decoder);
    }

    internal PixelSize Size(double divisor, bool preview) {
        double scale = Math.Min(1d / Math.Max(1, divisor), (preview ? 768d : 4096d) / Math.Max(Width, Height));
        return new(Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)));
    }
}

internal sealed unsafe class FfmpegOutput(GpuTexturePool? pool) : IDisposable {
    VideoTextureRenderer? _renderer;
    bool _gpuUnavailable;
    SwsContext* _colorScale, _maskScale;
    AVFrame* _readback, _maskReadback;
    byte[]? _intermediate, _mask;
    readonly byte*[] _planes = new byte*[4], _destination = new byte*[4];
    readonly int[] _pitch = new int[4], _strides = new int[4];

    internal VideoFrame? Render(AVFrame* decoded, AVFrame* mask, VideoPicture picture, PixelSize size, bool softwareOutput) {
        AVFrame* source = decoded;
        if (decoded->format == (int)AVPixelFormat.AV_PIX_FMT_D3D11) {
            var format = ((AVHWFramesContext*)decoded->hw_frames_ctx->data)->sw_format;
            if (pool != null && !softwareOutput && !_gpuUnavailable
                && decoded->crop_left == 0 && decoded->crop_top == 0
                && (mask == null || mask->crop_left == 0 && mask->crop_top == 0)
                && format is AVPixelFormat.AV_PIX_FMT_NV12 or AVPixelFormat.AV_PIX_FMT_P010LE) {
                try {
                    var color = ColorInfo.For(decoded, format);
                    _renderer ??= new VideoTextureRenderer(pool.Device);
                    var texture = pool.Render(size, target => _renderer.Draw(
                        Region(decoded), mask == null ? null : Region(mask), target, picture.Rotation,
                        color.Black, color.White, color.Center, color.Span, color.Kr, color.Kb));
                    return texture is null ? null : new VideoFrame(texture);
                } catch (Exception ex) when (ex is GpuException or SharpGenException or ExternalException
                    or InvalidOperationException or NotSupportedException or DllNotFoundException) {
                    Trace.TraceWarning("FFmpeg GPU presentation disabled for this player: {0}", ex.Message);
                    _gpuUnavailable = true;
                    _renderer?.Dispose();
                    _renderer = null;
                }
            }
            source = ReadBack(decoded, ref _readback);
            if (mask != null)
                mask = ReadBack(mask, ref _maskReadback);
        }

        var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888,
            picture.Premultiply ? AlphaFormat.Premul : AlphaFormat.Opaque);
        try {
            using var pixels = bitmap.Lock();
            RenderPixels(source, mask, picture, (byte*)pixels.Address, pixels.RowBytes, size);
            return new VideoFrame(bitmap);
        } catch {
            bitmap.Dispose();
            throw;
        }
    }

    static VideoTextureRenderer.Region Region(AVFrame* frame) => new(
        (nint)frame->data[0], (int)(nint)frame->data[1],
        frame->width - checked((int)(frame->crop_left + frame->crop_right)),
        frame->height - checked((int)(frame->crop_top + frame->crop_bottom)));

    static AVFrame* ReadBack(AVFrame* decoded, ref AVFrame* storage) {
        if (storage == null) {
            storage = ffmpeg.av_frame_alloc();
            if (storage == null)
                throw new OutOfMemoryException();
        }
        ffmpeg.av_frame_unref(storage);
        int status = ffmpeg.av_hwframe_transfer_data(storage, decoded, 0);
        if (status < 0)
            throw new GpuException($"无法读取 D3D11 解码帧（{status}）。");
        Check(ffmpeg.av_frame_copy_props(storage, decoded), "复制视频颜色信息");
        const int unalignedCrop = 1; // AV_FRAME_CROP_UNALIGNED
        Check(ffmpeg.av_frame_apply_cropping(storage, unalignedCrop), "裁切视频帧");
        return storage;
    }

    void RenderPixels(AVFrame* frame, AVFrame* alphaFrame, VideoPicture picture, byte* pixels, int stride, PixelSize size) {
        int w = size.Width, h = size.Height;
        int outW = picture.Rotation is 90 or 270 ? h : w;
        int outH = picture.Rotation is 90 or 270 ? w : h;
        var format = (AVPixelFormat)frame->format;
        var colors = ColorInfo.For(frame, format);
        _colorScale = ffmpeg.sws_getCachedContext(_colorScale, frame->width, frame->height, format,
            outW, outH, AVPixelFormat.AV_PIX_FMT_BGRA, ffmpeg.SWS_BILINEAR, null, null, null);
        if (_colorScale == null)
            throw new NotSupportedException("不支持此视频像素格式。");
        var coefficients = *(int_array4*)ffmpeg.sws_getCoefficients(colors.Matrix);
        Check(ffmpeg.sws_setColorspaceDetails(_colorScale, coefficients, colors.Full ? 1 : 0,
            coefficients, 1, 0, 1 << 16, 1 << 16), "设置视频色彩");
        int maskPitch = (outW + 63) & ~63;
        if (alphaFrame != null) {
            _maskScale = ffmpeg.sws_getCachedContext(_maskScale, alphaFrame->width, alphaFrame->height, AVPixelFormat.AV_PIX_FMT_GRAY8,
                outW, outH, AVPixelFormat.AV_PIX_FMT_GRAY8, ffmpeg.SWS_BILINEAR, null, null, null);
            if (_maskScale == null)
                throw new NotSupportedException("无法缩放视频遮罩。");
            var mask = Capacity(ref _mask, maskPitch * outH + 64);
            fixed (byte* alpha = mask) {
                _planes[0] = alphaFrame->data[0];
                _pitch[0] = alphaFrame->linesize[0];
                _destination[0] = alpha;
                _strides[0] = maskPitch;
                Check(ffmpeg.sws_scale(_maskScale, _planes, _pitch, 0, alphaFrame->height, _destination, _strides), "缩放视频遮罩");
            }
        }

        // swscale's x86 YUV → BGRA converter can store a full 16-pixel block at
        // the right edge. The bitmap does not guarantee padding after its last row.
        int rowBytes = outW * sizeof(uint);
        int stagingStride = (rowBytes + 63) & ~63;
        var staging = picture.Rotation != 0 || rowBytes != stagingStride
            ? Capacity(ref _intermediate, stagingStride * outH + 64) : null;
        fixed (byte* buffer = staging) {
            _destination[0] = buffer == null ? pixels : buffer;
            _strides[0] = buffer == null ? stride : stagingStride;
            for (uint i = 0; i < _planes.Length; i++) {
                _planes[i] = frame->data[i];
                _pitch[i] = frame->linesize[i];
            }
            Check(ffmpeg.sws_scale(_colorScale, _planes, _pitch, 0, frame->height, _destination, _strides), "转换视频颜色");

            if (picture.Rotation == 0 && !picture.Premultiply && !picture.OverwriteAlpha) {
                if (buffer != null) {
                    for (int y = 0; y < h; y++)
                        Buffer.MemoryCopy(buffer + y * stagingStride, pixels + y * stride, stride, rowBytes);
                }
                return;
            }
            for (int y = 0; y < h; y++) {
                var row = (uint*)(pixels + y * stride);
                for (int x = 0; x < w; x++) {
                    var (sx, sy) = picture.Rotation switch {
                        90 => (y, outH - 1 - x), 180 => (outW - 1 - x, outH - 1 - y),
                        270 => (outW - 1 - y, x), _ => (x, y)
                    };
                    uint pixel = *(uint*)(_destination[0] + sy * _strides[0] + sx * 4);
                    if (!picture.Premultiply) {
                        row[x] = pixel | 0xff000000;
                        continue;
                    }
                    // VP9 alpha packets encode full-range opacity in their Y plane.
                    uint alpha = alphaFrame != null ? _mask![sy * maskPitch + sx] : pixel >> 24;
                    row[x] = alpha << 24 |
                        (((pixel >> 16 & 255) * alpha + 127) / 255) << 16 |
                        (((pixel >> 8 & 255) * alpha + 127) / 255) << 8 |
                        ((pixel & 255) * alpha + 127) / 255;
                }
            }
        }
    }

    static byte[] Capacity(ref byte[]? buffer, int count) =>
        buffer == null || buffer.Length < count ? buffer = GC.AllocateUninitializedArray<byte>(count) : buffer;

    readonly record struct ColorInfo(int Matrix, bool Full, float Black, float White, float Center, float Span, float Kr, float Kb) {
        internal static ColorInfo For(AVFrame* frame, AVPixelFormat format) {
            var (matrix, kr, kb) = frame->colorspace switch {
                AVColorSpace.AVCOL_SPC_BT2020_NCL => (ffmpeg.SWS_CS_BT2020, .2627f, .0593f),
                AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M =>
                    (ffmpeg.SWS_CS_ITU601, .299f, .114f),
                AVColorSpace.AVCOL_SPC_BT709 => (ffmpeg.SWS_CS_ITU709, .2126f, .0722f),
                _ => frame->width >= 1280 || frame->height > 576
                    ? (ffmpeg.SWS_CS_ITU709, .2126f, .0722f) : (ffmpeg.SWS_CS_ITU601, .299f, .114f)
            };
            bool full = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG ||
                format is AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_YUVJ422P or AVPixelFormat.AV_PIX_FMT_YUVJ444P;
            return format == AVPixelFormat.AV_PIX_FMT_P010LE
                ? new(matrix, full, full ? 0 : 64 * 64 / 65535f, (full ? 1023 : 940) * 64 / 65535f,
                    512 * 64 / 65535f, (full ? 1023 : 896) * 64 / 65535f, kr, kb)
                : new(matrix, full, full ? 0 : 16 / 255f, full ? 1 : 235 / 255f,
                    128 / 255f, full ? 1 : 224 / 255f, kr, kb);
        }
    }

    public void Dispose() {
        _renderer?.Dispose();
        ffmpeg.sws_freeContext(_colorScale);
        ffmpeg.sws_freeContext(_maskScale);
        fixed (AVFrame** frame = &_readback) ffmpeg.av_frame_free(frame);
        fixed (AVFrame** mask = &_maskReadback) ffmpeg.av_frame_free(mask);
    }
}
