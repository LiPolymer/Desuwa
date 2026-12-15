using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Desuwa.Graphics;

namespace Desuwa.Media;

// The worker owns both handles. While a renderer is active, only use async client
// operations and zero-timeout event reads: the core may itself be waiting for us.
internal sealed unsafe partial class MpvContext : IDisposable {
    nint _handle, _renderer;
    GCHandle _signal;
    bool _observing, _video;
    int _width, _height, _rotation = -1;
    double _duration;
    string? _decoder;
    bool _ended;
    uint[]? _rotated;

    internal bool Ready => _video && _width > 0 && _height > 0 && _rotation >= 0;
    internal VideoInfo Info => _rotation is 90 or 270
        ? new(_height, _width, _duration, _ended, null, _decoder)
        : new(_width, _height, _duration, _ended, null, _decoder);

    static string Error(int status) => Marshal.PtrToStringUTF8(mpv_error_string(status))!;

    static void Check(int status) {
        if (status < 0)
            throw new InvalidOperationException($"libmpv：{Error(status)}");
    }

    void Option(string name, string value) => Check(mpv_set_option_string(_handle, name, value));

    void DisableScript(string name) {
        // Builds without scripting omit these options entirely (MPV_ERROR_OPTION_NOT_FOUND).
        int result = mpv_set_option_string(_handle, name, "no");
        if (result != -5)
            Check(result);
    }

    internal void Open(string path, nint device, AutoResetEvent signal, bool preview, double start) {
        if (mpv_client_api_version() is < 0x20006 or >= 0x30000)
            throw new NotSupportedException($"libmpv 版本不兼容。{Installation}");
        _handle = mpv_create();
        if (_handle == 0)
            throw new InvalidOperationException($"无法创建 libmpv 播放器。{Installation}");

        Option("config", "no");
        DisableScript("load-scripts");
        DisableScript("ytdl");
        DisableScript("load-stats-overlay");
        DisableScript("load-console");
        DisableScript("load-auto-profiles");
        DisableScript("load-select");
        DisableScript("load-positioning");
        DisableScript("load-commands");
        Option("access-references", "no");
        Option("autoload-files", "no");
        Option("resume-playback", "no");
        Option("audio-display", "no");
        Option("sid", "no");
        Option("osd-level", "0");
        Option("vo", "libmpv");
        Option("hwdec", device == 0 ? "no" : "d3d11va");
        Option("keep-open", "yes");
        Option("keep-open-pause", "no");
        // Validate the first decoded frame before starting the clock or playing any audio.
        Option("pause", "yes");
        if (preview)
            Option("aid", "no");
        if (start > 0)
            Option("start", start.ToString("F6", CultureInfo.InvariantCulture));
        Check(mpv_initialize(_handle));

        fixed (byte* api = device == 0 ? "sw"u8 : "d3d11"u8) {
            // Both mpv_d3d11_init_params and mpv_d3d11_fbo contain one COM pointer.
            RenderParam* parameters = stackalloc RenderParam[] {
                new(Param.Api, api), device == 0 ? default : new(Param.Device, &device), default
            };
            int result = mpv_render_context_create(out var renderer, _handle, parameters);
            if (result < 0 && device != 0)
                throw new GpuException(Error(result));
            Check(result);
            _renderer = renderer;
        }

        _signal = GCHandle.Alloc(signal);
        mpv_set_wakeup_callback(_handle, &Wake, GCHandle.ToIntPtr(_signal));
        mpv_render_context_set_update_callback(_renderer, &Wake, GCHandle.ToIntPtr(_signal));
        fixed (byte* load = "loadfile"u8) {
            var file = Marshal.StringToCoTaskMemUTF8(path);
            try {
                byte** args = stackalloc byte*[] { load, (byte*)file, null };
                Check(mpv_command_async(_handle, 0, args));
            } finally {
                Marshal.FreeCoTaskMem(file);
            }
        }
    }

    [UnmanagedCallersOnly]
    static void Wake(nint context) => ((AutoResetEvent)GCHandle.FromIntPtr(context).Target!).Set();

    internal void Apply(VideoSettings? previous, VideoSettings settings) {
        if (previous?.Volume != settings.Volume) {
            double volume = Math.Clamp(settings.Volume, 0, 1) * 100;
            Check(mpv_set_property_async(_handle, 0, "volume", Format.Double, &volume));
        }
        if (previous?.Muted != settings.Muted) {
            int mute = settings.Muted ? 1 : 0;
            Check(mpv_set_property_async(_handle, 0, "mute", Format.Flag, &mute));
        }
        if (previous?.Speed != settings.Speed) {
            double speed = Math.Clamp(settings.Speed, 0.1, 4);
            Check(mpv_set_property_async(_handle, 0, "speed", Format.Double, &speed));
        }
        if (previous?.Loop != settings.Loop) {
            fixed (byte* mode = settings.Loop ? "inf"u8 : "no"u8) {
                byte* value = mode;
                Check(mpv_set_property_async(_handle, 0, "loop-file", Format.String, &value));
            }
        }
        if ((previous is null || previous.Value.Rate <= 0) != (settings.Rate <= 0)) {
            int pause = settings.Rate <= 0 ? 1 : 0;
            Check(mpv_set_property_async(_handle, 0, "pause", Format.Flag, &pause));
        }
        if (_ended && settings.Loop) {
            fixed (byte* seek = "seek"u8, zero = "0"u8, absolute = "absolute"u8) {
                byte** args = stackalloc byte*[] { seek, zero, absolute, null };
                Check(mpv_command_async(_handle, 0, args));
            }
            _ended = false;
        }
    }

    internal void DrainEvents() {
        while (true) {
            Event* e = mpv_wait_event(_handle, 0);
            switch (e->Id) {
                case EventId.None:
                    return;
                case EventId.CommandReply:
                case EventId.SetPropertyReply:
                    Check(e->Error);
                    break;
                case EventId.PlaybackRestart when !_observing:
                    // The initial restart follows the first frame (or decoder EOF).
                    // Earlier property notifications can describe an unconfigured VO.
                    _observing = true;
                    Observe(Property.Image, "current-tracks/video/image", Format.Flag);
                    Observe(Property.Width, "dwidth", Format.Int64);
                    Observe(Property.Height, "dheight", Format.Int64);
                    Observe(Property.Rotation, "video-out-params/rotate", Format.Int64);
                    Observe(Property.Decoder, "hwdec-current", Format.String);
                    Observe(Property.Duration, "duration", Format.Double);
                    Observe(Property.Ended, "eof-reached", Format.Flag);
                    break;
                case EventId.PropertyChange:
                    Changed(e->Tag, (EventProperty*)e->Data);
                    break;
                case EventId.EndFile:
                    var end = (EndFile*)e->Data;
                    if (end->Reason == 5)
                        throw new InvalidDataException("不支持播放列表或外部媒体引用。");
                    Check(end->Error);
                    throw new InvalidDataException("未能读取视频画面。");
                case EventId.Shutdown:
                case EventId.QueueOverflow:
                    throw new InvalidOperationException($"libmpv：{e->Id}");
            }
        }
    }

    void Observe(Property tag, string name, Format format) => Check(mpv_observe_property(_handle, tag, name, format));

    void Changed(Property tag, EventProperty* property) {
        void* data = property->Data;
        if (property->Format == Format.None) {
            if (tag == Property.Decoder)
                _decoder = null;
            if (tag is Property.Width or Property.Height or Property.Image or Property.Rotation)
                throw new InvalidDataException("文件中没有可播放的视频轨道。");
            return;
        }
        switch (tag) {
            case Property.Image:
                if (*(int*)data != 0)
                    throw new InvalidDataException("不支持将静态图片或封面作为视频播放。");
                _video = true;
                break;
            case Property.Width: _width = (int)*(long*)data; break;
            case Property.Height: _height = (int)*(long*)data; break;
            case Property.Rotation: _rotation = (int)*(long*)data; break;
            case Property.Duration: _duration = *(double*)data; break;
            case Property.Ended: _ended = *(int*)data != 0; break;
            case Property.Decoder:
                var decoder = Marshal.PtrToStringUTF8(*(nint*)data);
                _decoder = decoder == "no" ? "software" : decoder;
                break;
        }
    }

    // Read only on device loss, rather than subscribing to another event every frame.
    internal double CapturePosition(AutoResetEvent signal) {
        if (mpv_get_property_async(_handle, Property.Position, "time-pos", Format.Double) < 0)
            return 0;
        while (true) {
            Event* e = mpv_wait_event(_handle, 0);
            if (e->Id == EventId.GetPropertyReply) {
                var value = (EventProperty*)e->Data;
                return e->Error >= 0 && value->Format == Format.Double ? *(double*)value->Data : 0;
            }
            if (e->Id is EventId.Shutdown or EventId.QueueOverflow or EventId.EndFile)
                return 0;
            if (e->Id == EventId.None) {
                if ((mpv_render_context_update(_renderer) & 1) != 0)
                    Skip();
                signal.WaitOne();
            }
        }
    }

    internal bool NextFrame() {
        if ((mpv_render_context_update(_renderer) & 1) == 0)
            return false;
        FrameInfo info;
        Check(mpv_render_context_get_info(_renderer, new(Param.NextFrame, &info)));
        // A pending frame can expire between update and get_info. Never consume
        // the next frame by blindly skipping when PRESENT has been cleared.
        const ulong present = 1, redraw = 2, repeat = 4;
        if ((info.Flags & present) == 0)
            return false;
        if ((info.Flags & (redraw | repeat)) == 0)
            return true;
        Skip(); // Startup redraws can have no image.
        return false;
    }

    internal void Skip() {
        int skip = 1;
        RenderParam* parameters = stackalloc RenderParam[] { new(Param.Skip, &skip), default };
        Check(mpv_render_context_render(_renderer, parameters));
    }

    internal void RenderTexture(nint texture) {
        RenderParam* parameters = stackalloc RenderParam[] { new(Param.Texture, &texture), default };
        int result = mpv_render_context_render(_renderer, parameters);
        if (result < 0)
            throw new GpuException(Error(result));
    }

    internal void RenderPixels(nint pixels, int stride, int width, int height) {
        // The SW backend scales but, unlike D3D11, does not apply the track rotation.
        if (_rotation is not (90 or 180 or 270)) {
            DrawPixels(pixels, stride, width, height);
            // mpv's bgr0 padding is undefined. Skia's opaque flag is a promise
            // about the pixels, not a request to fix their alpha during blending.
            if (stride == width * sizeof(uint))
                MakeOpaque(new Span<uint>((void*)pixels, width * height));
            else
                for (int y = 0; y < height; y++)
                    MakeOpaque(new Span<uint>((void*)(pixels + y * stride), width));
            return;
        }
        int sourceWidth = _rotation == 180 ? width : height;
        int sourceHeight = _rotation == 180 ? height : width;
        int pitch = (sourceWidth + 15) & ~15;
        if (_rotated == null || _rotated.Length < pitch * sourceHeight)
            _rotated = GC.AllocateUninitializedArray<uint>(pitch * sourceHeight);
        fixed (uint* source = _rotated) {
            DrawPixels((nint)source, pitch * sizeof(uint), sourceWidth, sourceHeight);
            int step = _rotation switch { 90 => -pitch, 180 => -1, _ => pitch };
            for (int y = 0; y < height; y++) {
                uint* row = (uint*)(pixels + y * stride);
                int first = _rotation switch {
                    90 => (sourceHeight - 1) * pitch + y,
                    180 => (sourceHeight - 1 - y) * pitch + width - 1,
                    _ => sourceWidth - 1 - y
                };
                for (int x = 0; x < width; x++)
                    row[x] = source[first + x * step] | 0xff000000;
            }
        }
    }

    static void MakeOpaque(Span<uint> pixels) {
        var alpha = new Vector<uint>(0xff000000);
        var vectors = MemoryMarshal.Cast<uint, Vector<uint>>(pixels);
        foreach (ref var block in vectors)
            block |= alpha;
        foreach (ref var pixel in pixels[(vectors.Length * Vector<uint>.Count)..])
            pixel |= 0xff000000;
    }

    void DrawPixels(nint pixels, int stride, int width, int height) {
        int* size = stackalloc int[] { width, height };
        nuint bytes = (nuint)stride;
        fixed (byte* format = "bgr0"u8) {
            RenderParam* parameters = stackalloc RenderParam[] {
                new(Param.Size, size), new(Param.PixelFormat, format), new(Param.Stride, &bytes),
                new(Param.Pointer, (void*)pixels), default
            };
            Check(mpv_render_context_render(_renderer, parameters));
        }
    }

    public void Dispose() {
        if (_handle == 0)
            return;
        if (_renderer != 0) {
            mpv_render_context_set_update_callback(_renderer, null, 0);
            mpv_set_wakeup_callback(_handle, null, 0);
            mpv_render_context_free(_renderer);
        }
        mpv_terminate_destroy(_handle);
        _handle = 0;
        if (_signal.IsAllocated)
            _signal.Free();
    }
}
