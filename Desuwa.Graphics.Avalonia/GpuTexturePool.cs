using Avalonia;
using Avalonia.Platform;
using Avalonia.Media.Imaging;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Desuwa.Graphics;

// One producer owns the immediate context. libmpv and other D3D11 renderers
// change its state, so never borrow Avalonia's device or another producer's.
public sealed class GpuTexturePool : IDisposable {
    readonly GpuBridge _bridge;
    readonly ID3D11Device _device;
    // Keep three producer slots available even when paused mirrors hold different frames.
    readonly List<GpuTexture> _textures = new(4);
    public nint Device => _device.NativePointer;

    public GpuTexturePool(GpuBridge bridge) {
        _bridge = bridge;
        ID3D11Device? device = null;
        try {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory4>();
            using var adapter = factory.EnumAdapterByLuid<IDXGIAdapter>(bridge.Adapter);
            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out device).CheckError();
            using var context = device!.ImmediateContext;
            using var multithread = context.QueryInterface<ID3D11Multithread>();
            multithread.SetMultithreadProtected(true);
            _device = device;
        } catch (SharpGenException ex) {
            device?.Dispose();
            throw new GpuException("无法创建匹配显示适配器的 D3D11 设备。", ex);
        }
    }

    // Null is backpressure, not a request to allocate more video memory.
    public GpuFrame? Render(PixelSize size, Action<nint> draw) {
        if (_bridge.Lost)
            throw new GpuException("合成器的图形设备已失效。");
        try {
            int pending = 0;
            for (int i = 0; i < _textures.Count; i++) {
                var slot = _textures[i];
                if (slot.Busy) {
                    if (!slot.Presented) pending++;
                    continue;
                }
                if (slot.Size != size) {
                    _textures.RemoveAt(i--);
                    slot.Release();
                    continue;
                }
                if (slot.Draw(draw) is { } frame) return frame;
                pending++;
            }
            if (pending >= 3) return null;
            var created = new GpuTexture(_bridge, _device, size);
            _textures.Add(created);
            return created.Draw(draw);
        } catch (SharpGenException ex) {
            throw new GpuException("D3D11 纹理不可用。", ex);
        }
    }

    public void Dispose() {
        foreach (var slot in _textures)
            slot.Release();
        _textures.Clear();
        _device.Dispose();
    }
}

internal sealed class GpuTexture {
    const uint MutexWaitMs = 2;
    const int WaitAbandoned = 0x80, WaitTimeout = 0x102;
    readonly ID3D11Texture2D _texture;
    ID3D11Device? _readDevice;
    ID3D11DeviceContext? _readContext;
    readonly IDXGIKeyedMutex _mutex;
    readonly PlatformHandle _handle;
    IPlatformRenderInterfaceImportedImage? _image;
    int _references = 1; // Pool + at most one outstanding submission.
    internal volatile bool Presented;
    internal bool Busy => Volatile.Read(ref _references) != 1;
    internal PixelSize Size { get; }
    internal GpuBridge Bridge { get; }

    internal GpuTexture(GpuBridge bridge, ID3D11Device device, PixelSize size) {
        Bridge = bridge;
        Size = size;
        _texture = device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm,
            (uint)size.Width, (uint)size.Height, mipLevels: 1, bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource,
            miscFlags: ResourceOptionFlags.SharedKeyedMutex));
        try {
            using var resource = _texture.QueryInterface<IDXGIResource>();
            _handle = new PlatformHandle(resource.SharedHandle, GpuBridge.HandleType);
            _mutex = _texture.QueryInterface<IDXGIKeyedMutex>();
        } catch {
            _texture.Dispose();
            throw;
        }
    }

    static unsafe int AcquireSync(IDXGIKeyedMutex mutex) {
        // Vortice 3.8.3 discards positive WAIT_* results. Call IDXGIKeyedMutex's
        // first method after IUnknown/IDXGIObject/IDXGIDeviceSubObject (3 + 4 + 1).
        const int acquireSyncSlot = 8;
        nint instance = mutex.NativePointer;
        var acquire = (delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)(*(nint**)instance)[acquireSyncSlot];
        int result = acquire(instance, 0, MutexWaitMs);
        GC.KeepAlive(mutex);
        return result;
    }

    internal GpuFrame? Draw(Action<nint> draw) {
        // The lease orders reader/writer access. Use the same key on both devices:
        // a coalesced frame may be discarded without ever acquiring a reader lock.
        int result = AcquireSync(_mutex);
        if (result == WaitTimeout)
            return null;
        if (result == WaitAbandoned)
            throw new GpuException("D3D11 共享纹理的互斥锁已失效。");
        if (result != 0) // S_OK is the only status that owns the lock.
            throw new GpuException($"无法锁定 D3D11 共享纹理（0x{result:X8}）。");
        try {
            draw(_texture.NativePointer);
        } finally {
            _mutex.ReleaseSync(0);
        }
        Presented = false;
        Interlocked.Increment(ref _references);
        return new GpuFrame(this);
    }

    // The submitted frame owns the slot until its last UI consumer releases it.
    // Only still capture maps pixels; playback never downloads a texture.
    internal Bitmap Readback() {
        // Vortice caches both wrappers. Disposing either per capture poisons the next read of this slot.
        var device = _readDevice ??= _texture.Device;
        var context = _readContext ??= device.ImmediateContext;
        using var staging = device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm,
            (uint)Size.Width, (uint)Size.Height, mipLevels: 1, bindFlags: BindFlags.None,
            usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read));
        if (AcquireSync(_mutex) != 0) throw new GpuException("视频帧仍在合成，请稍后再试。");
        try {
            context.CopyResource(staging, _texture);
        } finally {
            _mutex.ReleaseSync(0);
        }
        context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out var pixels).CheckError();
        try {
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Premul, pixels.DataPointer,
                Size, new Vector(96, 96), checked((int)pixels.RowPitch));
        } finally {
            context.Unmap(staging, 0);
        }
    }

    internal IBitmapImpl Snapshot() {
        if (Bridge.Lost)
            throw new GpuException("合成器的图形设备已失效。");
        _image ??= Bridge.Images.ImportImage(_handle, new PlatformGraphicsExternalImageProperties {
            Width = Size.Width, Height = Size.Height, TopLeftOrigin = true,
            Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm
        });
        return _image.SnapshotWithKeyedMutex(0, 0);
    }

    internal void Release() {
        if (Interlocked.Decrement(ref _references) != 0)
            return;
        if (_image != null)
            Bridge.Retire(_image);
        _readContext?.Dispose();
        _readDevice?.Dispose();
        _mutex.Dispose();
        _texture.Dispose();
    }
}
