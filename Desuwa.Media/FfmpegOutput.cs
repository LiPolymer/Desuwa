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

public enum VideoAlphaMode { Source, SideBySide }

internal readonly record struct VideoPicture(int Width, int Height, int Rotation, bool Packed, bool Premultiply, string Decoder) {
    internal static unsafe VideoPicture Inspect(FfmpegInput input, AVFrame* frame, VideoAlphaMode mode) {
        var format = (AVPixelFormat)frame->format;
        bool hardware = format == AVPixelFormat.AV_PIX_FMT_D3D11;
        if (hardware)
            format = ((AVHWFramesContext*)frame->hw_frames_ctx->data)->sw_format;
        // Hardware frames can carry remaining left/top crop after decoding.
        int width = frame->width - checked((int)(frame->crop_left + frame->crop_right));
        int height = frame->height - checked((int)(frame->crop_top + frame->crop_bottom));
        bool packed = mode == VideoAlphaMode.SideBySide;
        if (packed && (!input.IsMp4Family || input.VideoCodec != AVCodecID.AV_CODEC_ID_H264 ||
            (width & 3) != 0 || (height & 1) != 0 ||
            format is not (AVPixelFormat.AV_PIX_FMT_YUV420P or AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_NV12)))
            throw new NotSupportedException("左右遮罩需要 MP4 或 MOV、H.264 8-bit 4:2:0，及两块等宽、偶数尺寸的画面。");
        var desc = ffmpeg.av_pix_fmt_desc_get(format);
        bool alpha = packed || desc != null && (desc->flags & ffmpeg.AV_PIX_FMT_FLAG_ALPHA) != 0;
        width = Math.Max(1, (int)Math.Round(width / (packed ? 2d : 1d) * input.SampleAspect(frame)));
        if (input.Rotation is 90 or 270)
            (width, height) = (height, width);
        string decoder = hardware ? packed ? "FFmpeg D3D11VA · 色彩+遮罩" : "FFmpeg D3D11VA"
            : input.WebAlpha ? "FFmpeg libvpx · WebM Alpha（软件）" : "FFmpeg 软件";
        return new(width, height, input.Rotation, packed, alpha, decoder);
    }

    internal PixelSize Size(int divisor, bool preview) {
        double scale = Math.Min(1d / Math.Max(1, divisor), (preview ? 768d : 4096d) / Math.Max(Width, Height));
        return new(Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)));
    }
}

internal sealed unsafe class FfmpegOutput(GpuTexturePool? pool) : IDisposable {
    VideoTextureRenderer? _renderer;
    bool _gpuUnavailable;
    SwsContext* _colorScale, _maskScale;
    AVFrame* _readback;
    byte[]? _intermediate, _mask;
    readonly byte*[] _planes = new byte*[4], _destination = new byte*[4];
    readonly int[] _pitch = new int[4], _strides = new int[4];

    internal VideoFrame? Render(AVFrame* decoded, VideoPicture picture, PixelSize size, bool softwareOutput) {
        AVFrame* source = decoded;
        if (decoded->format == (int)AVPixelFormat.AV_PIX_FMT_D3D11) {
            var format = ((AVHWFramesContext*)decoded->hw_frames_ctx->data)->sw_format;
            if (pool != null && !softwareOutput && !_gpuUnavailable
                && decoded->crop_left == 0 && decoded->crop_top == 0
                && format is AVPixelFormat.AV_PIX_FMT_NV12 or AVPixelFormat.AV_PIX_FMT_P010LE) {
                try {
                    var color = ColorInfo.For(decoded, format);
                    _renderer ??= new VideoTextureRenderer(pool.Device);
                    var texture = pool.Render(size, target => _renderer.Draw((nint)decoded->data[0], (int)(nint)decoded->data[1],
                        target, decoded->width - (int)decoded->crop_right, decoded->height - (int)decoded->crop_bottom,
                        picture.Rotation, picture.Packed, color.Black, color.White, color.Center, color.Span, color.Kr, color.Kb));
                    return texture is null ? null : new VideoFrame(texture);
                } catch (Exception ex) when (ex is GpuException or SharpGenException or ExternalException
                    or InvalidOperationException or NotSupportedException or DllNotFoundException) {
                    Trace.TraceWarning("FFmpeg GPU presentation disabled for this player: {0}", ex.Message);
                    _gpuUnavailable = true;
                    _renderer?.Dispose();
                    _renderer = null;
                }
            }
            if (_readback == null) {
                _readback = ffmpeg.av_frame_alloc();
                if (_readback == null)
                    throw new OutOfMemoryException();
            }
            ffmpeg.av_frame_unref(_readback);
            int status = ffmpeg.av_hwframe_transfer_data(_readback, decoded, 0);
            if (status < 0)
                throw new GpuException($"无法读取 D3D11 解码帧（{status}）。");
            Check(ffmpeg.av_frame_copy_props(_readback, decoded), "复制视频颜色信息");
            const int unalignedCrop = 1; // AV_FRAME_CROP_UNALIGNED
            Check(ffmpeg.av_frame_apply_cropping(_readback, unalignedCrop), "裁切视频帧");
            source = _readback;
        }

        var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888,
            picture.Premultiply ? AlphaFormat.Premul : AlphaFormat.Opaque);
        try {
            using var pixels = bitmap.Lock();
            RenderPixels(source, picture, (byte*)pixels.Address, pixels.RowBytes, size);
            return new VideoFrame(bitmap);
        } catch {
            bitmap.Dispose();
            throw;
        }
    }

    void RenderPixels(AVFrame* frame, VideoPicture picture, byte* pixels, int stride, PixelSize size) {
        int sourceWidth = frame->width / (picture.Packed ? 2 : 1);
        int w = size.Width, h = size.Height;
        int outW = picture.Rotation is 90 or 270 ? h : w;
        int outH = picture.Rotation is 90 or 270 ? w : h;
        var format = (AVPixelFormat)frame->format;
        var colors = ColorInfo.For(frame, format);
        _colorScale = ffmpeg.sws_getCachedContext(_colorScale, sourceWidth, frame->height, format,
            outW, outH, AVPixelFormat.AV_PIX_FMT_BGRA, ffmpeg.SWS_BILINEAR, null, null, null);
        if (_colorScale == null)
            throw new NotSupportedException("不支持此视频像素格式。");
        var coefficients = *(int_array4*)ffmpeg.sws_getCoefficients(colors.Matrix);
        Check(ffmpeg.sws_setColorspaceDetails(_colorScale, coefficients, colors.Full ? 1 : 0,
            coefficients, 1, 0, 1 << 16, 1 << 16), "设置视频色彩");
        int maskPitch = (outW + 31) & ~31;
        if (picture.Packed) {
            _maskScale = ffmpeg.sws_getCachedContext(_maskScale, sourceWidth, frame->height, AVPixelFormat.AV_PIX_FMT_GRAY8,
                outW, outH, AVPixelFormat.AV_PIX_FMT_GRAY8, ffmpeg.SWS_BILINEAR, null, null, null);
            if (_maskScale == null)
                throw new NotSupportedException("无法缩放视频遮罩。");
            var mask = Capacity(ref _mask, maskPitch * outH + 64);
            fixed (byte* alpha = mask) {
                _planes[0] = frame->data[0] + sourceWidth;
                _pitch[0] = frame->linesize[0];
                _destination[0] = alpha;
                _strides[0] = maskPitch;
                Check(ffmpeg.sws_scale(_maskScale, _planes, _pitch, 0, frame->height, _destination, _strides), "缩放视频遮罩");
            }
        }

        int stagingStride = (outW * 4 + 31) & ~31;
        // SIMD swscale needs whole aligned output rows even when the bitmap
        // exposes a tight stride (e.g. 102 BGRA pixels = 408 bytes).
        var staging = picture.Rotation != 0 || (stride & 31) != 0
            ? Capacity(ref _intermediate, stagingStride * outH + 64) : null;
        fixed (byte* buffer = staging) {
            _destination[0] = buffer == null ? pixels : buffer;
            _strides[0] = buffer == null ? stride : stagingStride;
            for (uint i = 0; i < _planes.Length; i++) {
                _planes[i] = frame->data[i];
                _pitch[i] = frame->linesize[i];
            }
            Check(ffmpeg.sws_scale(_colorScale, _planes, _pitch, 0, frame->height, _destination, _strides), "转换视频颜色");

            if (buffer == null && !picture.Premultiply)
                return;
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
                    uint alpha = pixel >> 24;
                    if (picture.Packed) {
                        int mask = _mask![sy * maskPitch + sx];
                        alpha = (uint)(colors.Full ? mask : (Math.Clamp(mask - 16, 0, 219) * 255 + 109) / 219);
                    }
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
    }
}
