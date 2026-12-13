using System.Buffers;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Desuwa.CorePlugin.Sources.Files;

// The UI thread owns the queue, leases and LRU. Only Shell extraction runs on workers.
// Visible images stay pinned; unused ones are bounded by both count and decoded size.
internal sealed class FileIcons : IDisposable {
    const int WorkerCount = 2;
    const int MaxIdleImages = 256;
    const int MaxIdleBytes = 32 * 1024 * 1024;
    readonly Dictionary<Key, Request> _requests = [];
    readonly LinkedList<Request> _pending = new();
    readonly LinkedList<Request> _idle = new();
    int _workers, _idleBytes;
    bool _disposed;

    internal readonly record struct Key(string Path, DateTime Modified, long Length, int Pixels, bool IconOnly, bool IsDirectory);

    internal sealed class Request {
        internal Request(Key key) {
            Key = key;
            Node = new(this);
            IsShortcut = !key.IsDirectory && (key.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                key.Path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ||
                key.Path.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase));
        }

        internal Key Key { get; }
        internal bool IsShortcut { get; }
        internal LinkedListNode<Request> Node { get; }
        internal Bitmap? Image;
        internal int Bytes => Image is { PixelSize: var size } ? size.Width * size.Height * 4 : 0;
        internal int References;
        internal bool Complete;
        internal Action? Ready;
    }

    internal Request Acquire(Key key, Action ready) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_requests.TryGetValue(key, out var request)) {
            _requests.Add(key, request = new Request(key));
            _pending.AddLast(request.Node);
        } else if (request.Node.List == _idle) {
            _idle.Remove(request.Node);
            _idleBytes -= request.Bytes;
        }
        request.References++;
        if (!request.Complete)
            request.Ready += ready;
        if (_workers < WorkerCount && _pending.Count > 0)
            Load();
        return request;
    }

    internal void Release(Request request, Action ready) {
        request.Ready -= ready;
        if (--request.References != 0)
            return;
        if (request.Node.List == _pending) {
            _pending.Remove(request.Node);
            _requests.Remove(request.Key);
        } else if (request.Complete) {
            Retire(request);
        }
        // In-flight work can be shared again before it returns.
    }

    async void Load() {
        _workers++;
        try {
            while (_pending.First is { Value: var request }) {
                _pending.RemoveFirst();
                request.Image = await Task.Run(() => Extract(request));
                request.Complete = true;
                var ready = request.Ready;
                request.Ready = null;
                if (request.References == 0)
                    Retire(request);
                else
                    ready?.Invoke();
            }
        } finally {
            _workers--;
        }
    }

    void Retire(Request request) {
        if (_disposed || request.Image == null) {
            _requests.Remove(request.Key);
            request.Image?.Dispose();
            return;
        }
        _idle.AddLast(request.Node);
        _idleBytes += request.Bytes;
        while (_idle.Count > MaxIdleImages || _idleBytes > MaxIdleBytes)
            EvictFirst();
    }

    void EvictFirst() {
        var request = _idle.First!.Value;
        _idle.RemoveFirst();
        _idleBytes -= request.Bytes;
        _requests.Remove(request.Key);
        request.Image!.Dispose();
    }

    public void Dispose() {
        _disposed = true;
        _pending.Clear();
        while (_idle.Count > 0)
            EvictFirst();
        _requests.Clear();
    }

    static Bitmap? Extract(Request request) {
        if (!OperatingSystem.IsWindows() || CoInitializeEx(0, 0) < 0)
            return null;
        try {
            var key = request.Key;
            var iid = typeof(IImageFactory).GUID;
            if (SHCreateItemFromParsingName(key.Path, 0, in iid, out var factory) < 0)
                return null;
            try {
                // RESIZETOFIT asks the Shell for a thumbnail with automatic native icon fallback.
                const uint resizeToFit = 0, iconOnly = 0x4;
                uint flags = key.IconOnly || request.IsShortcut ? iconOnly : resizeToFit;
                if (factory.GetImage(new Size(key.Pixels, key.Pixels), flags, out var handle) < 0)
                    return null;
                try {
                    return ReadBitmap(handle);
                } finally {
                    DeleteObject(handle);
                }
            } finally {
                Marshal.ReleaseComObject(factory);
            }
        } catch (COMException) {
            return null;
        } finally {
            CoUninitialize();
        }
    }

    static Bitmap? ReadBitmap(nint handle) {
        if (GetObjectW(handle, Marshal.SizeOf<NativeBitmap>(), out var info) == 0 || info.Width < 1 || info.Height < 1)
            return null;
        var header = new BitmapHeader { Size = 40, Width = info.Width, Height = -info.Height, Planes = 1, Depth = 32 };
        int stride = info.Width * 4, bytes = stride * info.Height;
        var buffer = ArrayPool<byte>.Shared.Rent(bytes);
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        var dc = CreateCompatibleDC(0);
        try {
            var data = pin.AddrOfPinnedObject();
            if (GetDIBits(dc, handle, 0, info.Height, data, ref header, 0) != info.Height)
                return null;
            // Some thumbnail providers return BGRX with zero in every alpha byte.
            var pixels = MemoryMarshal.Cast<byte, uint>(buffer.AsSpan(0, bytes));
            var alpha = info.BitsPerPixel == 32 && pixels.ContainsAnyExceptInRange(0u, 0x00ffffffu)
                ? AlphaFormat.Premul : AlphaFormat.Opaque;
            return new Bitmap(PixelFormat.Bgra8888, alpha, data,
                new PixelSize(info.Width, info.Height), new Vector(96, 96), stride);
        } finally {
            DeleteDC(dc);
            pin.Free();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageFactory {
        [PreserveSig] int GetImage(Size size, uint flags, out nint bitmap);
    }

    [StructLayout(LayoutKind.Sequential)] readonly record struct Size(int Width, int Height);
    [StructLayout(LayoutKind.Sequential)] struct NativeBitmap {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPerPixel;
        public nint Bits;
    }
    [StructLayout(LayoutKind.Sequential)] struct BitmapHeader {
        public int Size, Width, Height;
        public ushort Planes, Depth;
        public int Compression, SizeImage, XResolution, YResolution, Colors, Important;
    }

    [DllImport("ole32.dll")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string path, nint binding, in Guid iid, out IImageFactory factory);
    [DllImport("gdi32.dll")] static extern int GetObjectW(nint handle, int size, out NativeBitmap bitmap);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern int GetDIBits(nint dc, nint bitmap, int first, int count, nint data, ref BitmapHeader info, int usage);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint handle);
}
