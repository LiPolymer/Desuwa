using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Desuwa.CorePlugin.Sources.MediaSession;

internal enum SmtcPlaybackStatus {
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5
}

internal readonly record struct SmtcTimeline(
    TimeSpan StartTime,
    TimeSpan EndTime,
    TimeSpan Position,
    DateTimeOffset LastUpdatedTime);

internal readonly record struct SmtcMediaProperties(
    string Title,
    string Artist,
    string AlbumTitle,
    byte[]? ThumbnailBytes);

internal static class SmtcInterop {
    const int S_OK = 0;
    const int S_FALSE = 1;
    const int E_NOINTERFACE = unchecked((int)0x80004002);
    const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    const int RO_INIT_MULTITHREADED = 1;
    const uint MaxThumbnailBytes = 16 * 1024 * 1024;

    static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    static readonly Guid IID_IAgileObject = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
    static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    internal static readonly Guid IID_SessionManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    internal static readonly Guid IID_SessionManager = new("cace8eac-e86e-504a-ab31-5ff8ff1bce49");
    internal static readonly Guid IID_Session = new("7148c835-9b14-5ae2-ab85-dc9b1c14e1a8");
    internal static readonly Guid IID_MediaProperties = new("68856cf6-adb4-54b2-ac16-05837907acb6");
    internal static readonly Guid IID_PlaybackInfo = new("94b4b6cf-e8ba-51ad-87a7-c10ade106127");
    internal static readonly Guid IID_TimelineProperties = new("ede34136-6f25-588d-8ecf-ea5b6735aaa5");

    internal static readonly Guid IID_AsyncCompleted_SessionManager = new("10f0074e-923d-5510-8f4a-dde37754ca0e");
    internal static readonly Guid IID_AsyncCompleted_MediaProperties = new("84593a3d-951a-55b6-8353-5205e577797b");
    internal static readonly Guid IID_AsyncCompleted_StreamWithContentType = new("3dddecf4-1d39-58e8-83b1-dbed541c7f35");
    internal static readonly Guid IID_AsyncCompleted_BufferProgress = new("06386a7a-e009-5b0b-ab68-a8e48b516647");

    internal static readonly Guid IID_Handler_CurrentSessionChanged = new("228bd0ed-1fa2-5e9b-a6ec-42566173103b");
    internal static readonly Guid IID_Handler_SessionsChanged = new("2e2a8630-dc8c-530a-9746-bc984d4b029e");
    internal static readonly Guid IID_Handler_TimelineChanged = new("e8bf62af-fac1-5fff-9053-0bf191ae777e");
    internal static readonly Guid IID_Handler_PlaybackInfoChanged = new("2bdf1426-d41f-5896-897f-efc0b0fa7392");
    internal static readonly Guid IID_Handler_MediaPropertiesChanged = new("0f2ce2b7-afa7-5ed0-8cb6-8c40cf9b3a5f");

    static readonly Guid IID_RandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    static readonly Guid IID_BufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    static readonly Guid IID_Buffer = new("905a0fe0-bc53-11df-8c49-001e4fc686da");
    static readonly Guid IID_BufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");

    const string RuntimeClass_SessionManager = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
    const string RuntimeClass_Buffer = "Windows.Storage.Streams.Buffer";

    static readonly unsafe nint AsyncCompletedVTable = CreateVTable((nint)(delegate* unmanaged[Stdcall]<nint, nint, int, int>)&OnAsyncCompletedInvoke);
    static readonly unsafe nint TypedEventVTable = CreateVTable((nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&OnTypedEventInvoke);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int RoInitialize(int initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern unsafe int RoGetActivationFactory(nint activatableClassId, Guid* iid, nint* factory);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern unsafe int WindowsCreateString(char* sourceString, uint length, nint* hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern unsafe char* WindowsGetStringRawBuffer(nint hstring, uint* length);

    internal static void EnsureWinRtInitialized() {
        int hr = RoInitialize(RO_INIT_MULTITHREADED);
        if (hr != S_OK && hr != S_FALSE && hr != RPC_E_CHANGED_MODE)
            Marshal.ThrowExceptionForHR(hr);
    }

    internal static unsafe nint QueryInterface(nint unk, Guid iid) {
        if (unk == 0)
            return 0;
        var vtbl = *(nint**)unk;
        var qi = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtbl[0];
        nint result = 0;
        int hr = qi(unk, &iid, &result);
        return hr == S_OK ? result : 0;
    }

    internal static unsafe void AddRef(nint unk) {
        if (unk == 0)
            return;
        var vtbl = *(nint**)unk;
        var addRef = (delegate* unmanaged[Stdcall]<nint, uint>)vtbl[1];
        addRef(unk);
    }

    internal static unsafe void Release(nint unk) {
        if (unk == 0)
            return;
        var vtbl = *(nint**)unk;
        var release = (delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2];
        release(unk);
    }

    internal static unsafe void CloseAndRelease(nint unk) {
        if (unk == 0)
            return;
        nint closable = QueryInterface(unk, IID_IClosable);
        if (closable != 0) {
            try {
                var vtbl = *(nint**)closable;
                var close = (delegate* unmanaged[Stdcall]<nint, int>)vtbl[6];
                _ = close(closable);
            } finally {
                Release(closable);
            }
        }
        Release(unk);
    }

    internal static async Task<nint> RequestSessionManagerAsync(CancellationToken ct) {
        EnsureWinRtInitialized();
        nint op = BeginRequestSessionManager();
        try {
            return await AwaitAsyncOperationPointerAsync(op, IID_AsyncCompleted_SessionManager, hasProgress: false, ct).ConfigureAwait(false);
        } finally {
            CloseAsyncInfoAndRelease(op);
        }
    }

    static unsafe nint BeginRequestSessionManager() {
        nint factory = GetActivationFactory(RuntimeClass_SessionManager, IID_SessionManagerStatics);
        try {
            var vtbl = *(nint**)factory;
            var requestAsync = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[6];
            nint op = 0;
            int hr = requestAsync(factory, &op);
            Marshal.ThrowExceptionForHR(hr);
            return op;
        } finally {
            Release(factory);
        }
    }

    internal static unsafe nint GetCurrentSession(nint manager) {
        var vtbl = *(nint**)manager;
        var getCurrent = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[6];
        nint session = 0;
        int hr = getCurrent(manager, &session);
        Marshal.ThrowExceptionForHR(hr);
        return session;
    }

    internal static unsafe long AddTypedEvent(nint target, int addSlot, Guid handlerIid, Action<nint, nint> callback, out nint handlerComPtr) {
        handlerComPtr = CreateComDelegate(TypedEventVTable, handlerIid, callback);
        var vtbl = *(nint**)target;
        var addFn = (delegate* unmanaged[Stdcall]<nint, nint, long*, int>)vtbl[addSlot];
        long token = 0;
        int hr = addFn(target, handlerComPtr, &token);
        if (hr != S_OK) {
            Release(handlerComPtr);
            handlerComPtr = 0;
            Marshal.ThrowExceptionForHR(hr);
        }
        return token;
    }

    internal static unsafe void RemoveTypedEvent(nint target, int removeSlot, long token, nint handlerComPtr) {
        try {
            if (target != 0 && token != 0) {
                var vtbl = *(nint**)target;
                var removeFn = (delegate* unmanaged[Stdcall]<nint, long, int>)vtbl[removeSlot];
                _ = removeFn(target, token);
            }
        } finally {
            if (handlerComPtr != 0)
                Release(handlerComPtr);
        }
    }

    internal static unsafe string GetSourceAppUserModelId(nint session) {
        var vtbl = *(nint**)session;
        var getId = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[6];
        nint hstr = 0;
        int hr = getId(session, &hstr);
        if (hr != S_OK)
            return string.Empty;
        return ReadAndDeleteHString(hstr);
    }

    internal static unsafe SmtcPlaybackStatus GetPlaybackStatus(nint session) {
        var vtbl = *(nint**)session;
        var getInfo = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[9];
        nint info = 0;
        int hr = getInfo(session, &info);
        if (hr != S_OK || info == 0)
            return SmtcPlaybackStatus.Closed;
        try {
            var infoVtbl = *(nint**)info;
            var getStatus = (delegate* unmanaged[Stdcall]<nint, int*, int>)infoVtbl[7];
            int status = 0;
            hr = getStatus(info, &status);
            return hr == S_OK && Enum.IsDefined(typeof(SmtcPlaybackStatus), status)
                ? (SmtcPlaybackStatus)status
                : SmtcPlaybackStatus.Closed;
        } finally {
            Release(info);
        }
    }

    internal static unsafe SmtcTimeline GetTimelineProperties(nint session) {
        var vtbl = *(nint**)session;
        var getTimeline = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[8];
        nint timeline = 0;
        int hr = getTimeline(session, &timeline);
        if (hr != S_OK || timeline == 0)
            return new SmtcTimeline(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.UtcNow);
        try {
            var tv = *(nint**)timeline;
            long startTicks = 0, endTicks = 0, posTicks = 0, lastUpdatedFileTime = 0;
            _ = ((delegate* unmanaged[Stdcall]<nint, long*, int>)tv[6])(timeline, &startTicks);
            _ = ((delegate* unmanaged[Stdcall]<nint, long*, int>)tv[7])(timeline, &endTicks);
            _ = ((delegate* unmanaged[Stdcall]<nint, long*, int>)tv[10])(timeline, &posTicks);
            _ = ((delegate* unmanaged[Stdcall]<nint, long*, int>)tv[11])(timeline, &lastUpdatedFileTime);

            var lastUpdated = lastUpdatedFileTime > 0
                ? SafeFromFileTime(lastUpdatedFileTime)
                : DateTimeOffset.UtcNow;

            return new SmtcTimeline(
                TimeSpan.FromTicks(Math.Max(0, startTicks)),
                TimeSpan.FromTicks(Math.Max(0, endTicks)),
                TimeSpan.FromTicks(Math.Max(0, posTicks)),
                lastUpdated);
        } finally {
            Release(timeline);
        }
    }

    internal static async Task<SmtcMediaProperties> GetMediaPropertiesAsync(nint session, bool includeThumbnail, CancellationToken ct) {
        EnsureWinRtInitialized();
        nint op = BeginTryGetMediaProperties(session);
        if (op == 0)
            return new SmtcMediaProperties(string.Empty, string.Empty, string.Empty, null);

        nint props = 0;
        try {
            props = await AwaitAsyncOperationPointerAsync(op, IID_AsyncCompleted_MediaProperties, hasProgress: false, ct).ConfigureAwait(false);
        } finally {
            CloseAsyncInfoAndRelease(op);
        }

        if (props == 0)
            return new SmtcMediaProperties(string.Empty, string.Empty, string.Empty, null);

        try {
            var (title, artist, albumTitle, streamRef) = ReadMediaPropertiesFields(props, includeThumbnail);
            byte[]? thumbBytes = null;
            if (streamRef != 0) {
                try {
                    thumbBytes = await ReadThumbnailBytesAsync(streamRef, ct).ConfigureAwait(false);
                } finally {
                    Release(streamRef);
                }
            }
            return new SmtcMediaProperties(title, artist, albumTitle, thumbBytes);
        } finally {
            Release(props);
        }
    }

    static unsafe nint BeginTryGetMediaProperties(nint session) {
        var vtbl = *(nint**)session;
        var tryGetProps = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[7];
        nint op = 0;
        int hr = tryGetProps(session, &op);
        return hr == S_OK ? op : 0;
    }

    static unsafe (string Title, string Artist, string AlbumTitle, nint StreamRef) ReadMediaPropertiesFields(nint props, bool includeThumbnail) {
        var pv = *(nint**)props;
        string title = ReadHStringProperty(props, pv[6]);
        string artist = ReadHStringProperty(props, pv[9]);
        string albumTitle = ReadHStringProperty(props, pv[10]);
        nint streamRef = 0;
        if (includeThumbnail) {
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)pv[15])(props, &streamRef);
            if (hr != S_OK)
                streamRef = 0;
        }
        return (title, artist, albumTitle, streamRef);
    }

    static async Task<byte[]?> ReadThumbnailBytesAsync(nint streamRef, CancellationToken ct) {
        nint openOp = BeginOpenRead(streamRef);
        if (openOp == 0)
            return null;

        nint streamWithContentType = 0;
        try {
            streamWithContentType = await AwaitAsyncOperationPointerAsync(openOp, IID_AsyncCompleted_StreamWithContentType, hasProgress: false, ct).ConfigureAwait(false);
        } finally {
            CloseAsyncInfoAndRelease(openOp);
        }

        if (streamWithContentType == 0)
            return null;

        try {
            var (ras, inputStream, size) = OpenInputStream(streamWithContentType);
            if (ras == 0 || inputStream == 0 || size == 0) {
                if (inputStream != 0)
                    CloseAndRelease(inputStream);
                if (ras != 0)
                    Release(ras);
                return null;
            }
            try {
                return await ReadAllInputStreamBytesAsync(inputStream, size, ct).ConfigureAwait(false);
            } finally {
                CloseAndRelease(inputStream);
                Release(ras);
            }
        } finally {
            CloseAndRelease(streamWithContentType);
        }
    }

    static unsafe nint BeginOpenRead(nint streamRef) {
        var srv = *(nint**)streamRef;
        var openReadAsync = (delegate* unmanaged[Stdcall]<nint, nint*, int>)srv[6];
        nint openOp = 0;
        int hr = openReadAsync(streamRef, &openOp);
        return hr == S_OK ? openOp : 0;
    }

    static unsafe (nint Ras, nint InputStream, uint Size) OpenInputStream(nint streamWithContentType) {
        nint ras = QueryInterface(streamWithContentType, IID_RandomAccessStream);
        if (ras == 0)
            return (0, 0, 0);

        var rv = *(nint**)ras;
        ulong size = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, ulong*, int>)rv[6])(ras, &size);
        if (hr != S_OK || size == 0 || size > MaxThumbnailBytes) {
            Release(ras);
            return (0, 0, 0);
        }

        nint inputStream = 0;
        hr = ((delegate* unmanaged[Stdcall]<nint, ulong, nint*, int>)rv[8])(ras, 0, &inputStream);
        if (hr != S_OK || inputStream == 0) {
            Release(ras);
            return (0, 0, 0);
        }

        return (ras, inputStream, (uint)size);
    }

    static async Task<byte[]?> ReadAllInputStreamBytesAsync(nint inputStream, uint expectedSize, CancellationToken ct) {
        nint buffer = CreateWinRtBuffer(expectedSize);
        if (buffer == 0)
            return null;

        try {
            using var ms = new MemoryStream((int)expectedSize);
            uint remaining = expectedSize;

            while (remaining > 0) {
                ct.ThrowIfCancellationRequested();
                SetBufferLength(buffer, 0);

                nint readOp = BeginReadBuffer(inputStream, buffer, remaining);
                if (readOp == 0)
                    break;

                nint resultBuffer = 0;
                try {
                    resultBuffer = await AwaitAsyncOperationPointerAsync(readOp, IID_AsyncCompleted_BufferProgress, hasProgress: true, ct).ConfigureAwait(false);
                } finally {
                    CloseAsyncInfoAndRelease(readOp);
                }

                nint activeBuf = resultBuffer != 0 ? resultBuffer : buffer;
                try {
                    uint bytesRead = GetBufferLength(activeBuf);
                    if (bytesRead == 0)
                        break;
                    CopyBufferToStream(activeBuf, bytesRead, ms);
                    remaining = bytesRead >= remaining ? 0 : remaining - bytesRead;
                } finally {
                    if (resultBuffer != 0)
                        Release(resultBuffer);
                }
            }

            return ms.Length > 0 ? ms.ToArray() : null;
        } finally {
            Release(buffer);
        }
    }

    static unsafe nint BeginReadBuffer(nint inputStream, nint buffer, uint count) {
        var isv = *(nint**)inputStream;
        var readAsync = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, nint*, int>)isv[6];
        nint readOp = 0;
        int hr = readAsync(inputStream, buffer, count, 0, &readOp);
        return hr == S_OK ? readOp : 0;
    }

    static unsafe nint CreateWinRtBuffer(uint capacity) {
        nint factory = GetActivationFactory(RuntimeClass_Buffer, IID_BufferFactory);
        try {
            var fv = *(nint**)factory;
            var create = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)fv[6];
            nint buffer = 0;
            int hr = create(factory, capacity, &buffer);
            Marshal.ThrowExceptionForHR(hr);
            return buffer;
        } finally {
            Release(factory);
        }
    }

    static unsafe uint GetBufferLength(nint buffer) {
        nint ibuf = QueryInterface(buffer, IID_Buffer);
        if (ibuf == 0)
            return 0;
        try {
            var bv = *(nint**)ibuf;
            uint len = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)bv[7])(ibuf, &len);
            return hr == S_OK ? len : 0;
        } finally {
            Release(ibuf);
        }
    }

    static unsafe void SetBufferLength(nint buffer, uint length) {
        nint ibuf = QueryInterface(buffer, IID_Buffer);
        if (ibuf == 0)
            return;
        try {
            var bv = *(nint**)ibuf;
            _ = ((delegate* unmanaged[Stdcall]<nint, uint, int>)bv[8])(ibuf, length);
        } finally {
            Release(ibuf);
        }
    }

    static unsafe void CopyBufferToStream(nint buffer, uint length, MemoryStream target) {
        nint byteAccess = QueryInterface(buffer, IID_BufferByteAccess);
        if (byteAccess == 0)
            return;
        try {
            var bav = *(nint**)byteAccess;
            byte* data = null;
            // IBufferByteAccess inherits IUnknown directly (slot 3 = Buffer)
            int hr = ((delegate* unmanaged[Stdcall]<nint, byte**, int>)bav[3])(byteAccess, &data);
            if (hr == S_OK && data != null)
                target.Write(new ReadOnlySpan<byte>(data, checked((int)length)));
        } finally {
            Release(byteAccess);
        }
    }

    static async Task<nint> AwaitAsyncOperationPointerAsync(nint op, Guid handlerIid, bool hasProgress, CancellationToken ct) {
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        nint handlerPtr = CreateComDelegate(
            AsyncCompletedVTable,
            handlerIid,
            new Action<nint, int>((_, status) => tcs.TrySetResult(status)));

        try {
            int putSlot = hasProgress ? 8 : 6;
            int getSlot = hasProgress ? 10 : 8;
            PutCompletedHandler(op, putSlot, handlerPtr);

            using var reg = ct.Register(static state => ((TaskCompletionSource<int>)state!).TrySetCanceled(), tcs);
            int status = await tcs.Task.ConfigureAwait(false);
            if (status == 2) // Canceled
                throw new OperationCanceledException(ct);
            if (status != 1) // Not Completed
                ThrowAsyncError(op);

            return GetOperationResults(op, getSlot);
        } finally {
            Release(handlerPtr);
        }
    }

    static unsafe void PutCompletedHandler(nint op, int slot, nint handlerPtr) {
        var vtbl = *(nint**)op;
        var putCompleted = (delegate* unmanaged[Stdcall]<nint, nint, int>)vtbl[slot];
        int hr = putCompleted(op, handlerPtr);
        Marshal.ThrowExceptionForHR(hr);
    }

    static unsafe nint GetOperationResults(nint op, int slot) {
        nint result = 0;
        var vtbl = *(nint**)op;
        var getResults = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[slot];
        int hr = getResults(op, &result);
        Marshal.ThrowExceptionForHR(hr);
        return result;
    }

    static unsafe void ThrowAsyncError(nint op) {
        nint info = QueryInterface(op, IID_IAsyncInfo);
        if (info == 0)
            throw new COMException("WinRT async operation failed.");
        try {
            var iv = *(nint**)info;
            int errorCode = unchecked((int)0x80004005);
            _ = ((delegate* unmanaged[Stdcall]<nint, int*, int>)iv[8])(info, &errorCode);
            Marshal.ThrowExceptionForHR(errorCode);
        } finally {
            Release(info);
        }
    }

    static unsafe void CloseAsyncInfoAndRelease(nint op) {
        if (op == 0)
            return;
        nint info = QueryInterface(op, IID_IAsyncInfo);
        if (info != 0) {
            try {
                var iv = *(nint**)info;
                _ = ((delegate* unmanaged[Stdcall]<nint, int>)iv[10])(info);
            } finally {
                Release(info);
            }
        }
        Release(op);
    }

    static unsafe nint GetActivationFactory(string runtimeClass, Guid iid) {
        fixed (char* ptr = runtimeClass) {
            nint hstr = 0;
            int hr = WindowsCreateString(ptr, (uint)runtimeClass.Length, &hstr);
            Marshal.ThrowExceptionForHR(hr);
            try {
                nint factory = 0;
                hr = RoGetActivationFactory(hstr, &iid, &factory);
                Marshal.ThrowExceptionForHR(hr);
                return factory;
            } finally {
                _ = WindowsDeleteString(hstr);
            }
        }
    }

    static unsafe string ReadHStringProperty(nint instance, nint fnPtr) {
        nint hstr = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)fnPtr)(instance, &hstr);
        return hr == S_OK ? ReadAndDeleteHString(hstr) : string.Empty;
    }

    static unsafe string ReadAndDeleteHString(nint hstr) {
        if (hstr == 0)
            return string.Empty;
        try {
            uint len = 0;
            char* raw = WindowsGetStringRawBuffer(hstr, &len);
            return raw != null && len > 0 ? new string(raw, 0, checked((int)len)) : string.Empty;
        } finally {
            _ = WindowsDeleteString(hstr);
        }
    }

    static DateTimeOffset SafeFromFileTime(long fileTime) {
        try {
            return DateTimeOffset.FromFileTime(fileTime);
        } catch (ArgumentOutOfRangeException) {
            return DateTimeOffset.UtcNow;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ComDelegateBox {
        public nint VTable;
        public int RefCount;
        public Guid InterfaceId;
        public nint GcHandle;
    }

    static unsafe nint CreateVTable(nint invokeFn) {
        var vtbl = (nint*)NativeMemory.AllocZeroed(4 * (nuint)sizeof(nint));
        vtbl[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&OnQueryInterface;
        vtbl[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&OnAddRef;
        vtbl[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&OnRelease;
        vtbl[3] = invokeFn;
        return (nint)vtbl;
    }

    static unsafe nint CreateComDelegate(nint vtable, Guid iid, object callback) {
        var box = (ComDelegateBox*)NativeMemory.AllocZeroed((nuint)sizeof(ComDelegateBox));
        box->VTable = vtable;
        box->RefCount = 1;
        box->InterfaceId = iid;
        box->GcHandle = GCHandle.ToIntPtr(GCHandle.Alloc(callback));
        return (nint)box;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static unsafe int OnQueryInterface(nint thisPtr, Guid* riid, nint* ppvObject) {
        if (ppvObject == null)
            return unchecked((int)0x80004003); // E_POINTER
        *ppvObject = 0;
        if (riid == null)
            return E_NOINTERFACE;

        var box = (ComDelegateBox*)thisPtr;
        var requested = *riid;
        if (requested == IID_IUnknown || requested == IID_IAgileObject || requested == box->InterfaceId) {
            Interlocked.Increment(ref box->RefCount);
            *ppvObject = thisPtr;
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static unsafe uint OnAddRef(nint thisPtr) {
        var box = (ComDelegateBox*)thisPtr;
        return (uint)Interlocked.Increment(ref box->RefCount);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static unsafe uint OnRelease(nint thisPtr) {
        var box = (ComDelegateBox*)thisPtr;
        int remaining = Interlocked.Decrement(ref box->RefCount);
        if (remaining == 0) {
            var handle = GCHandle.FromIntPtr(box->GcHandle);
            if (handle.IsAllocated)
                handle.Free();
            NativeMemory.Free(box);
        }
        return (uint)remaining;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static unsafe int OnAsyncCompletedInvoke(nint thisPtr, nint asyncOp, int asyncStatus) {
        var box = (ComDelegateBox*)thisPtr;
        var handle = GCHandle.FromIntPtr(box->GcHandle);
        if (handle.IsAllocated && handle.Target is Action<nint, int> action) {
            try {
                action(asyncOp, asyncStatus);
            } catch {
                // Never propagate managed exceptions across COM boundary
            }
        }
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static unsafe int OnTypedEventInvoke(nint thisPtr, nint sender, nint args) {
        var box = (ComDelegateBox*)thisPtr;
        var handle = GCHandle.FromIntPtr(box->GcHandle);
        if (handle.IsAllocated && handle.Target is Action<nint, nint> action) {
            try {
                action(sender, args);
            } catch {
                // Never propagate managed exceptions across COM boundary
            }
        }
        return S_OK;
    }
}
