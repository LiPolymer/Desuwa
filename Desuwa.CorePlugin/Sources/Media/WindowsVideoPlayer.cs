using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Desuwa.CorePlugin.Elements.Video;

namespace Desuwa.CorePlugin.Sources.Media;

[SupportedOSPlatform("windows")]
internal sealed class WindowsVideoPlayer : IDisposable {
    const uint ClsctxInprocServer = 1;
    const uint MfVersion = 0x00020070;
    const uint DxgiFormatB8G8R8A8Unorm = 87;
    const uint WicBitmapCacheOnLoad = 2;
    const uint WicBitmapLockRead = 1;
    const int MaxVideoDimension = 4096;

    static readonly Guid ClsidMfMediaEngineClassFactory = new("b44392da-499b-446b-a4cb-005fead0e6d5");
    static readonly Guid IidMfMediaEngineClassFactory = new("4D645ACE-26AA-4688-9BE1-DF3516990B93");
    static readonly Guid MfMediaEngineCallback = new("c60381b8-83a4-41f8-a3d0-de05076849a9");
    static readonly Guid MfMediaEngineVideoOutputFormat = new("5066893c-8cf9-42bc-8b8a-472212e52726");
    static readonly Guid ClsidWicImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    static readonly Guid IidWicImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    static readonly Guid WicPixelFormat32bppBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");

    static readonly Lock InitLock = new();
    static bool _mfStarted;

    readonly NotifySink _sink;
    readonly bool _preview;
    bool _previewCaptured;
    IMFMediaEngine? _engine;
    IWICImagingFactory? _wicFactory;
    IWICBitmap? _wicBitmap;
    readonly List<VideoFrame> _buffers = [];
    int _videoWidth;
    int _videoHeight;
    double _durationSeconds;
    bool _paused;
    bool _muted = true;
    double _volume = 0.5;
    double _speed = 1.0;
    bool _loop = true;
    bool _ready;
    volatile bool _disposed;

    internal VideoFrame? Frame { get; private set; }
    internal VideoPlaybackMetrics Metrics { get; } = new();
    internal double Position => _engine?.GetCurrentTime() ?? 0;
    internal bool Ended { get; private set; }
    public int VideoWidth => _videoWidth;
    public int VideoHeight => _videoHeight;
    public double DurationSeconds => _durationSeconds;
    public bool IsReady => _ready;
    public bool HasError { get; private set; }

    public event Action? FrameReady;
    public event Action? MetadataChanged;
    public event Action? ErrorChanged;

    public WindowsVideoPlayer(bool preview = false) {
        EnsureMediaFoundationStarted();
        _sink = new NotifySink(this);
        _preview = preview;
        try {
            InitializeEngine();
        } catch {
            Dispose();
            throw;
        }
    }

    internal Bitmap TakePreview() {
        if (!_previewCaptured || Frame == null)
            throw new InvalidDataException("未能读取视频画面。");
        var frame = Frame;
        _buffers.Remove(frame);
        Frame = null;
        return frame.Bitmap;
    }

    static void EnsureMediaFoundationStarted() {
        lock (InitLock) {
            if (_mfStarted)
                return;
            // Ignore RPC_E_CHANGED_MODE if the thread is already initialized in another apartment.
            _ = CoInitializeEx(0, 2 /* COINIT_APARTMENTTHREADED */);
            ThrowIfFailed(MFStartup(MfVersion, 0));
            _mfStarted = true;
        }
    }

    void InitializeEngine() {
        ThrowIfFailed(CoCreateInstance(
            in ClsidWicImagingFactory, 0, ClsctxInprocServer, in IidWicImagingFactory, out var wicObj));
        _wicFactory = (IWICImagingFactory)wicObj;

        ThrowIfFailed(MFCreateAttributes(out var attrs, 2));
        try {
            ThrowIfFailed(attrs.SetUnknown(in MfMediaEngineCallback, _sink));
            ThrowIfFailed(attrs.SetUINT32(in MfMediaEngineVideoOutputFormat, DxgiFormatB8G8R8A8Unorm));

            ThrowIfFailed(CoCreateInstance(
                in ClsidMfMediaEngineClassFactory, 0, ClsctxInprocServer, in IidMfMediaEngineClassFactory, out var factoryObj));
            var factory = (IMFMediaEngineClassFactory)factoryObj;
            try {
                ThrowIfFailed(factory.CreateInstance(0, attrs, out _engine));
            } finally {
                ReleaseCom(factory);
            }
        } finally {
            ReleaseCom(attrs);
        }

        ApplyPlaybackSettings();
    }

    public void Load(string? path) {
        if (_disposed || _engine == null)
            return;

        _previewCaptured = false;
        _ready = false;
        Ended = false;
        HasError = false;
        _durationSeconds = 0;
        ReleaseFrameBuffers();

        if (string.IsNullOrWhiteSpace(path)) {
            _engine.SetSource(null);
            MetadataChanged?.Invoke();
            return;
        }

        string uri;
        try {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full)) {
                HasError = true;
                ErrorChanged?.Invoke();
                MetadataChanged?.Invoke();
                return;
            }
            uri = new Uri(full).AbsoluteUri;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException) {
            HasError = true;
            ErrorChanged?.Invoke();
            MetadataChanged?.Invoke();
            return;
        }

        ApplyPlaybackSettings();
        ThrowIfFailed(_engine.SetAutoPlay(_paused ? 0 : 1));
        ThrowIfFailed(_engine.SetSource(uri));
        ThrowIfFailed(_engine.Load());
    }

    public void SetPaused(bool paused) {
        if (_paused == paused)
            return;
        _paused = paused;
        if (_disposed || _engine == null)
            return;
        _engine.SetAutoPlay(paused ? 0 : 1);
        if (_ready && !Ended) {
            if (paused)
                _engine.Pause();
            else
                _engine.Play();
        }
    }

    public void SetMuted(bool muted) {
        _muted = muted;
        if (!_disposed && _engine != null)
            _engine.SetMuted(muted ? 1 : 0);
    }

    public void SetVolume(double volume) {
        _volume = Math.Clamp(volume, 0, 1);
        if (!_disposed && _engine != null)
            _engine.SetVolume(_volume);
    }

    public void SetPlaybackSpeed(double speed) {
        _speed = Math.Clamp(speed, 0.1, 4.0);
        if (!_disposed && _engine != null) {
            _engine.SetDefaultPlaybackRate(_speed);
            _engine.SetPlaybackRate(_speed);
        }
    }

    public void SetLoop(bool loop) {
        _loop = loop;
        if (_disposed || _engine == null)
            return;
        _engine.SetLoop(loop ? 1 : 0);
        if (loop && Ended) {
            Ended = false;
            _engine.SetCurrentTime(0);
            if (!_paused)
                _engine.Play();
        }
    }

    public bool TryTransferFrame(out long pts) {
        pts = 0;
        if (_disposed || _engine == null || !_ready || _wicBitmap == null || Ended)
            return false;
        Metrics.Queries++;
        if (_engine.OnVideoStreamTick(out pts) != 0) {
            Metrics.EmptyQueries++;
            return false;
        }
        return TransferCurrentFrame();
    }

    void ApplyPlaybackSettings() {
        if (_engine == null)
            return;
        _engine.SetLoop(_loop ? 1 : 0);
        _engine.SetMuted(_muted ? 1 : 0);
        _engine.SetVolume(_volume);
        _engine.SetDefaultPlaybackRate(_speed);
        _engine.SetPlaybackRate(_speed);
    }

    void HandleMediaEvent(uint eventId) {
        // Keep the first successful transfer intact until the awaiting caller takes ownership.
        if (_disposed || _engine == null || _previewCaptured)
            return;

        const uint evtError = 5;
        const uint evtLoadedMetadata = 10;
        const uint evtCanPlay = 14;
        const uint evtEnded = 19;
        const uint evtFormatChange = 1000;
        const uint evtFirstFrameReady = 1009;

        switch (eventId) {
            case evtError:
                HasError = true;
                _ready = false;
                ErrorChanged?.Invoke();
                MetadataChanged?.Invoke();
                break;

            case evtLoadedMetadata:
            case evtFormatChange:
                RefreshVideoGeometry();
                MetadataChanged?.Invoke();
                break;

            case evtCanPlay:
            case evtFirstFrameReady:
                RefreshVideoGeometry();
                _ready = _wicBitmap != null;
                if (_ready) {
                    ApplyPlaybackSettings();
                    if (_paused)
                        _engine.Pause();
                    else
                        _engine.Play();
                    // CANPLAY can precede the first decoded frame. Don't freeze an empty
                    // transfer into the gallery cache while the decoder is still starting.
                    if (Frame == null && (eventId == evtFirstFrameReady ? TransferCurrentFrame() : TryTransferFrame(out _))) {
                        _previewCaptured = _preview;
                        FrameReady?.Invoke();
                    }
                }
                MetadataChanged?.Invoke();
                break;

            case evtEnded:
                if (_loop) {
                    _engine.SetCurrentTime(0);
                    if (!_paused)
                        _engine.Play();
                } else {
                    Ended = true;
                    MetadataChanged?.Invoke();
                }
                break;
        }
    }

    void RefreshVideoGeometry() {
        if (_disposed || _engine == null || _wicFactory == null)
            return;

        if (_engine.GetNativeVideoSize(out var w, out var h) < 0 || w == 0 || h == 0)
            return;

        var (width, height) = _preview
            ? PreviewFrame.Fit(w, h)
            : ((int)Math.Min(w, MaxVideoDimension), (int)Math.Min(h, MaxVideoDimension));
        var duration = _engine.GetDuration();
        _durationSeconds = double.IsFinite(duration) && duration > 0 ? duration : 0;

        if (width != _videoWidth || height != _videoHeight || _wicBitmap == null) {
            ReleaseFrameBuffers();
            _videoWidth = width;
            _videoHeight = height;
            if (_wicFactory.CreateBitmap((uint)width, (uint)height, in WicPixelFormat32bppBgra, WicBitmapCacheOnLoad, out var wicBitmap) >= 0)
                _wicBitmap = wicBitmap;
        }
    }

    VideoFrame WritableFrame() {
        foreach (var buffer in _buffers) {
            if (buffer.Readers == 0)
                return buffer;
        }
        var frame = new VideoFrame(new PixelSize(_videoWidth, _videoHeight));
        _buffers.Add(frame);
        return frame;
    }

    unsafe bool TransferCurrentFrame() {
        if (_engine == null || _wicBitmap == null || _videoWidth <= 0 || _videoHeight <= 0)
            return false;

        var destRect = new NativeRect { Left = 0, Top = 0, Right = _videoWidth, Bottom = _videoHeight };
        if (_engine.TransferVideoFrame(_wicBitmap, 0, in destRect, 0) < 0)
            return false;

        var wicRect = new WicRect { X = 0, Y = 0, Width = _videoWidth, Height = _videoHeight };
        if (_wicBitmap.Lock(in wicRect, WicBitmapLockRead, out var wicLock) < 0)
            return false;

        try {
            if (wicLock.GetStride(out var srcStride) < 0 ||
                wicLock.GetDataPointer(out var bufferSize, out var srcPtr) < 0 ||
                srcPtr == 0)
                return false;

            int rowBytes = _videoWidth * 4;
            if (srcStride < rowBytes || (long)srcStride * (_videoHeight - 1) + rowBytes > bufferSize)
                return false;
            var frame = WritableFrame();
            using var dstLock = frame.Bitmap.Lock();
            var dstStride = dstLock.RowBytes;
            var srcBase = (byte*)srcPtr;
            var dstBase = (byte*)dstLock.Address;
            int bytes = rowBytes * _videoHeight;
            if (srcStride == rowBytes && dstStride == rowBytes) {
                Buffer.MemoryCopy(srcBase, dstBase, bytes, bytes);
            } else {
                for (int y = 0; y < _videoHeight; y++)
                    Buffer.MemoryCopy(srcBase + (long)y * srcStride, dstBase + y * dstStride, dstStride, rowBytes);
            }
            Frame = frame;
            Metrics.CopiedBytes += bytes;
            Metrics.TransferredFrames++;
            return true;
        } finally {
            ReleaseCom(wicLock);
        }
    }

    void ReleaseFrameBuffers() {
        Frame = null;
        foreach (var frame in _buffers)
            frame.Retire();
        _buffers.Clear();
        ReleaseCom(_wicBitmap);
        _wicBitmap = null;
        _videoWidth = 0;
        _videoHeight = 0;
    }

    static void ThrowIfFailed(int hr) {
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
    }

    static void ReleaseCom(object? obj) {
        if (obj != null && Marshal.IsComObject(obj))
            Marshal.ReleaseComObject(obj);
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        Metrics.IsActive = false;
        FrameReady = null;
        MetadataChanged = null;
        ErrorChanged = null;

        try {
            _engine?.Shutdown();
        } catch (COMException) {
            // Ignore shutdown errors during teardown.
        }
        ReleaseFrameBuffers();
        ReleaseCom(_engine);
        _engine = null;
        ReleaseCom(_wicFactory);
        _wicFactory = null;
    }

    sealed class NotifySink(WindowsVideoPlayer owner) : IMFMediaEngineNotify {
        public int EventNotify(uint eventId, nuint param1, uint param2) {
            if (!owner._disposed)
                Dispatcher.UIThread.Post(() => owner.HandleMediaEvent(eventId));
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WicRect {
        public int X, Y, Width, Height;
    }

    [ComImport, Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaEngineNotify {
        [PreserveSig] int EventNotify(uint eventId, nuint param1, uint param2);
    }

    [ComImport, Guid("4D645ACE-26AA-4688-9BE1-DF3516990B93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaEngineClassFactory {
        [PreserveSig] int CreateInstance(uint dwFlags, IMFAttributes pAttr, out IMFMediaEngine ppPlayer);
        [PreserveSig] int CreateTimeRange(out nint ppTimeRange);
        [PreserveSig] int CreateError(out nint ppError);
    }

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFAttributes {
        [PreserveSig] int GetItem(in Guid guidKey, nint pValue);
        [PreserveSig] int GetItemType(in Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(in Guid guidKey, nint value, out int pbResult);
        [PreserveSig] int Compare(nint pTheirs, int matchType, out int pbResult);
        [PreserveSig] int GetUINT32(in Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(in Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(in Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(in Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(in Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(in Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(in Guid guidKey, out nint ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(in Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(in Guid guidKey, nint pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(in Guid guidKey, out nint ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(in Guid guidKey, in Guid riid, out nint ppv);
        [PreserveSig] int SetItem(in Guid guidKey, nint value);
        [PreserveSig] int DeleteItem(in Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(in Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(in Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(in Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(in Guid guidKey, in Guid guidValue);
        [PreserveSig] int SetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(in Guid guidKey, nint pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(in Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);
    }

    [ComImport, Guid("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaEngine {
        [PreserveSig] int GetError(out nint ppError);
        [PreserveSig] int SetErrorCode(int error);
        [PreserveSig] int SetSourceElements(nint pSrcElements);
        [PreserveSig] int SetSource([MarshalAs(UnmanagedType.BStr)] string? pUrl);
        [PreserveSig] int GetCurrentSource([MarshalAs(UnmanagedType.BStr)] out string? ppUrl);
        [PreserveSig] ushort GetNetworkState();
        [PreserveSig] int GetPreload();
        [PreserveSig] int SetPreload(int preload);
        [PreserveSig] int GetBuffered(out nint ppBuffered);
        [PreserveSig] int Load();
        [PreserveSig] int CanPlayType([MarshalAs(UnmanagedType.BStr)] string type, out int pAnswer);
        [PreserveSig] ushort GetReadyState();
        [PreserveSig] int IsSeeking();
        [PreserveSig] double GetCurrentTime();
        [PreserveSig] int SetCurrentTime(double seekTime);
        [PreserveSig] double GetStartTime();
        [PreserveSig] double GetDuration();
        [PreserveSig] int IsPaused();
        [PreserveSig] double GetDefaultPlaybackRate();
        [PreserveSig] int SetDefaultPlaybackRate(double rate);
        [PreserveSig] double GetPlaybackRate();
        [PreserveSig] int SetPlaybackRate(double rate);
        [PreserveSig] int GetPlayed(out nint ppPlayed);
        [PreserveSig] int GetSeekable(out nint ppSeekable);
        [PreserveSig] int IsEnded();
        [PreserveSig] int GetAutoPlay();
        [PreserveSig] int SetAutoPlay(int autoPlay);
        [PreserveSig] int GetLoop();
        [PreserveSig] int SetLoop(int loop);
        [PreserveSig] int Play();
        [PreserveSig] int Pause();
        [PreserveSig] int GetMuted();
        [PreserveSig] int SetMuted(int muted);
        [PreserveSig] double GetVolume();
        [PreserveSig] int SetVolume(double volume);
        [PreserveSig] int HasVideo();
        [PreserveSig] int HasAudio();
        [PreserveSig] int GetNativeVideoSize(out uint cx, out uint cy);
        [PreserveSig] int GetVideoAspectRatio(out uint cx, out uint cy);
        [PreserveSig] int Shutdown();
        [PreserveSig] int TransferVideoFrame([MarshalAs(UnmanagedType.IUnknown)] object pDstSurf, nint pSrc, in NativeRect pDst, nint pBorderClr);
        [PreserveSig] int OnVideoStreamTick(out long pPts);
    }

    [ComImport, Guid("00000123-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapLock {
        [PreserveSig] int GetSize(out uint puiWidth, out uint puiHeight);
        [PreserveSig] int GetStride(out uint pcbStride);
        [PreserveSig] int GetDataPointer(out uint pcbBufferSize, out nint ppbData);
        [PreserveSig] int GetPixelFormat(out Guid pPixelFormat);
    }

    [ComImport, Guid("00000121-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmap {
        [PreserveSig] int GetSize(out uint puiWidth, out uint puiHeight);
        [PreserveSig] int GetPixelFormat(out Guid pPixelFormat);
        [PreserveSig] int GetResolution(out double pDpiX, out double pDpiY);
        [PreserveSig] int CopyPalette(nint pIPalette);
        [PreserveSig] int CopyPixels(nint prc, uint cbStride, uint cbBufferSize, nint pbBuffer);
        [PreserveSig] int Lock(in WicRect prcLock, uint flags, out IWICBitmapLock ppILock);
        [PreserveSig] int SetPalette(nint pIPalette);
        [PreserveSig] int SetResolution(double dpiX, double dpiY);
    }

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICImagingFactory {
        [PreserveSig] int CreateDecoderFromFilename(nint wzFilename, nint pguidVendor, uint dwDesiredAccess, uint metadataOptions, out nint ppIDecoder);
        [PreserveSig] int CreateDecoderFromStream(nint pIStream, nint pguidVendor, uint metadataOptions, out nint ppIDecoder);
        [PreserveSig] int CreateDecoderFromFileHandle(nint hFile, nint pguidVendor, uint metadataOptions, out nint ppIDecoder);
        [PreserveSig] int CreateComponentInfo(in Guid clsidComponent, out nint ppIInfo);
        [PreserveSig] int CreateDecoder(in Guid guidContainerFormat, nint pguidVendor, out nint ppIDecoder);
        [PreserveSig] int CreateEncoder(in Guid guidContainerFormat, nint pguidVendor, out nint ppIEncoder);
        [PreserveSig] int CreatePalette(out nint ppIPalette);
        [PreserveSig] int CreateFormatConverter(out nint ppIFormatConverter);
        [PreserveSig] int CreateBitmapScaler(out nint ppIBitmapScaler);
        [PreserveSig] int CreateBitmapClipper(out nint ppIBitmapClipper);
        [PreserveSig] int CreateBitmapFlipRotator(out nint ppIBitmapFlipRotator);
        [PreserveSig] int CreateStream(out nint ppIWICStream);
        [PreserveSig] int CreateColorContext(out nint ppIWICColorContext);
        [PreserveSig] int CreateColorTransformer(out nint ppIWICColorTransformer);
        [PreserveSig] int CreateBitmap(uint uiWidth, uint uiHeight, in Guid pixelFormat, uint option, out IWICBitmap ppIBitmap);
    }

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

    [DllImport("mfplat.dll")]
    static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll")]
    static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);
}
