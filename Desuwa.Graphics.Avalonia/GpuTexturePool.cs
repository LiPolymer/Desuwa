using Avalonia;
using Avalonia.Platform;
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
    readonly GpuTexture?[] _textures = new GpuTexture[3];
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
            for (int i = 0; i < _textures.Length; i++) {
                var slot = _textures[i];
                if (slot is { Busy: true })
                    continue;
                if (slot == null || slot.Size != size) {
                    slot?.Release();
                    _textures[i] = null;
                    _textures[i] = slot = new GpuTexture(_bridge, _device, size);
                }
                if (slot.Draw(draw) is { } frame)
                    return frame;
            }
            return null;
        } catch (SharpGenException ex) {
            throw new GpuException("D3D11 纹理不可用。", ex);
        }
    }

    public void Dispose() {
        foreach (var slot in _textures)
            slot?.Release();
        Array.Clear(_textures);
        _device.Dispose();
    }
}

internal sealed class GpuTexture {
    const uint MutexWaitMs = 2;
    const int WaitAbandoned = 0x80, WaitTimeout = 0x102;
    readonly ID3D11Texture2D _texture;
    readonly IDXGIKeyedMutex _mutex;
    readonly PlatformHandle _handle;
    IPlatformRenderInterfaceImportedImage? _image;
    int _references = 1; // Pool + at most one outstanding submission.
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
        Interlocked.Increment(ref _references);
        return new GpuFrame(this);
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
        _mutex.Dispose();
        _texture.Dispose();
    }
}
