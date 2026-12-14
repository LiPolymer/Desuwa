using System.Runtime.InteropServices;

namespace Desuwa.Media;

// libmpv client API 2.6 (mpv 0.42): client.h, render.h and render_d3d11.h.
internal sealed unsafe partial class MpvContext {
    const string Library = "libmpv-2.dll";
    internal const string Installation = "尝试将 libmpv 0.42+ LGPL 版 libmpv-2.dll 放在应用程序目录中。";

    static MpvContext() {
        // Resolve from the app, not the working directory, PATH, or dotnet's install directory.
        var module = new Lazy<nint>(() => NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, Library),
            typeof(MpvContext).Assembly, DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32));
        NativeLibrary.SetDllImportResolver(typeof(MpvContext).Assembly, (name, _, _) => name == Library ? module.Value : 0);
    }

    enum Format { None, String, Flag = 3, Int64, Double }
    enum EventId { None, Shutdown, GetPropertyReply = 3, SetPropertyReply, CommandReply, EndFile = 7,
        PlaybackRestart = 21, PropertyChange, QueueOverflow = 24 }
    enum Property : ulong { Width = 1, Height, Rotation, Image, Duration, Decoder, Ended, Position }
    enum Param { Api = 1, NextFrame = 11, Skip = 13, Size = 17, PixelFormat, Stride, Pointer, Device, Texture }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct RenderParam(Param type, void* data) {
        readonly Param _type = type;
        readonly void* _data = data;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FrameInfo {
        internal ulong Flags;
        internal long TargetTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Event {
        internal EventId Id;
        internal int Error;
        internal Property Tag;
        internal void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventProperty {
        internal byte* Name;
        internal Format Format;
        internal void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EndFile {
        internal int Reason;
        internal int Error;
    }

    [LibraryImport(Library)]
    private static partial uint mpv_client_api_version();

    [LibraryImport(Library)]
    private static partial nint mpv_create();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_set_option_string(nint handle, string name, string value);

    [LibraryImport(Library)]
    private static partial int mpv_initialize(nint handle);

    [LibraryImport(Library)]
    private static partial void mpv_terminate_destroy(nint handle);

    [LibraryImport(Library)]
    private static partial nint mpv_error_string(int error);

    [LibraryImport(Library)]
    private static partial void mpv_set_wakeup_callback(nint handle, delegate* unmanaged<nint, void> callback, nint data);

    [LibraryImport(Library)]
    private static partial Event* mpv_wait_event(nint handle, double timeout);

    [LibraryImport(Library)]
    private static partial int mpv_command_async(nint handle, ulong tag, byte** args);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_observe_property(nint handle, Property tag, string name, Format format);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_get_property_async(nint handle, Property tag, string name, Format format);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int mpv_set_property_async(nint handle, ulong tag, string name, Format format, void* value);

    [LibraryImport(Library)]
    private static partial int mpv_render_context_create(out nint context, nint handle, RenderParam* parameters);

    [LibraryImport(Library)]
    private static partial void mpv_render_context_set_update_callback(nint context, delegate* unmanaged<nint, void> callback, nint data);

    [LibraryImport(Library)]
    private static partial ulong mpv_render_context_update(nint context);

    [LibraryImport(Library)]
    private static partial int mpv_render_context_get_info(nint context, RenderParam parameter);

    [LibraryImport(Library)]
    private static partial int mpv_render_context_render(nint context, RenderParam* parameters);

    [LibraryImport(Library)]
    private static partial void mpv_render_context_free(nint context);
}
