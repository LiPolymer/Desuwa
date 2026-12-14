using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Desuwa.CorePlugin.Sources.Audio;

internal sealed class WasapiLoopbackCapture : IDisposable {
    public delegate void SamplesCallback(ReadOnlySpan<float> monoSamples, int sampleRate);

    readonly SamplesCallback _onSamples;
    readonly Lock _gate = new();
    Thread? _thread;
    ManualResetEventSlim? _wakeEvent;
    volatile bool _stopRequested;
    volatile bool _reacquireRequested;
    bool _disposed;

    public WasapiLoopbackCapture(SamplesCallback onSamples) {
        ArgumentNullException.ThrowIfNull(onSamples);
        _onSamples = onSamples;
    }

    public void Start() {
        if (!OperatingSystem.IsWindows())
            return;

        lock (_gate) {
            if (_disposed || _thread != null)
                return;

            _stopRequested = false;
            _reacquireRequested = false;
            _wakeEvent = new ManualResetEventSlim(false);
            var thread = new Thread(CaptureLoop) {
                Name = "Desuwa WASAPI Loopback",
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.MTA);
            _thread = thread;
            thread.Start();
        }
    }

    public void Stop() {
        Thread? thread;
        ManualResetEventSlim? wakeEvent;
        lock (_gate) {
            thread = _thread;
            wakeEvent = _wakeEvent;
            if (thread == null)
                return;
            _stopRequested = true;
            wakeEvent?.Set();
        }

        if (Thread.CurrentThread != thread)
            thread.Join(TimeSpan.FromSeconds(2));

        lock (_gate) {
            if (_thread == thread)
                _thread = null;
            if (_wakeEvent == wakeEvent) {
                wakeEvent?.Dispose();
                _wakeEvent = null;
            }
        }
    }

    public void Dispose() {
        lock (_gate) {
            if (_disposed)
                return;
            _disposed = true;
        }
        Stop();
    }

    void RequestReacquire() {
        _reacquireRequested = true;
        try {
            _wakeEvent?.Set();
        } catch (ObjectDisposedException) {
            // Capture is already tearing down.
        }
    }

    [SupportedOSPlatform("windows")]
    void CaptureLoop() {
        int coInitHr = CoInitializeEx(nint.Zero, COINIT_MULTITHREADED);
        bool comInitialized = coInitHr is 0 or 1; // S_OK or S_FALSE

        IMMDeviceEnumerator? enumerator = null;
        NotificationClient? notificationClient = null;
        float[] monoScratch = new float[8192];

        try {
            var clsidEnumerator = ClsidMMDeviceEnumerator;
            var iidEnumerator = typeof(IMMDeviceEnumerator).GUID;
            int hr = CoCreateInstance(in clsidEnumerator, nint.Zero, CLSCTX_ALL, in iidEnumerator, out nint enumPtr);
            if (hr < 0 || enumPtr == nint.Zero)
                return;

            try {
                enumerator = (IMMDeviceEnumerator)Marshal.GetObjectForIUnknown(enumPtr);
            } finally {
                Marshal.Release(enumPtr);
            }

            notificationClient = new NotificationClient(this);
            enumerator.RegisterEndpointNotificationCallback(notificationClient);

            int backoffMs = 250;
            while (!_stopRequested) {
                _reacquireRequested = false;
                _wakeEvent?.Reset();

                bool acquired = TryRunDeviceSession(enumerator, ref monoScratch, out bool invalidated);
                if (_stopRequested)
                    break;

                if (acquired && invalidated) {
                    // Device changed or invalidated; reset backoff and retry immediately.
                    backoffMs = 250;
                    _wakeEvent?.Wait(50);
                } else {
                    _wakeEvent?.Wait(backoffMs);
                    backoffMs = Math.Min(backoffMs * 2, 4000);
                }
            }
        } catch {
            // Audio capture is best-effort; never crash the host process.
        } finally {
            if (enumerator != null) {
                if (notificationClient != null) {
                    try {
                        enumerator.UnregisterEndpointNotificationCallback(notificationClient);
                    } catch {
                        // Ignore during shutdown.
                    }
                }
                ReleaseCom(enumerator);
            }
            if (comInitialized)
                CoUninitialize();
        }
    }

    [SupportedOSPlatform("windows")]
    bool TryRunDeviceSession(IMMDeviceEnumerator enumerator, ref float[] monoScratch, out bool invalidated) {
        invalidated = false;
        IMMDevice? device = null;
        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;
        nint mixFormatPtr = nint.Zero;
        bool started = false;

        try {
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device);
            if (hr < 0 || device == null)
                return false;

            var iidAudioClient = typeof(IAudioClient).GUID;
            hr = device.Activate(in iidAudioClient, CLSCTX_ALL, nint.Zero, out nint clientPtr);
            if (hr < 0 || clientPtr == nint.Zero)
                return false;

            try {
                audioClient = (IAudioClient)Marshal.GetObjectForIUnknown(clientPtr);
            } finally {
                Marshal.Release(clientPtr);
            }

            hr = audioClient.GetMixFormat(out mixFormatPtr);
            if (hr < 0 || mixFormatPtr == nint.Zero)
                return false;

            if (!TryParseWaveFormat(mixFormatPtr, out var format))
                return false;

            const long bufferDuration100Ns = 1_000_000; // 100 ms shared loopback buffer
            hr = audioClient.Initialize(
                AudioClientShareMode.Shared,
                AUDCLNT_STREAMFLAGS_LOOPBACK,
                bufferDuration100Ns,
                0,
                mixFormatPtr,
                nint.Zero);
            if (hr < 0)
                return false;

            var iidCapture = typeof(IAudioCaptureClient).GUID;
            hr = audioClient.GetService(in iidCapture, out nint capturePtr);
            if (hr < 0 || capturePtr == nint.Zero)
                return false;

            try {
                captureClient = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(capturePtr);
            } finally {
                Marshal.Release(capturePtr);
            }

            int pollMs = 8;
            if (audioClient.GetDevicePeriod(out long defaultPeriodHns, out _) == 0 && defaultPeriodHns > 0)
                pollMs = Math.Clamp((int)(defaultPeriodHns / 20_000), 4, 15);

            hr = audioClient.Start();
            if (hr < 0)
                return false;
            started = true;

            while (!_stopRequested && !_reacquireRequested) {
                while (!_stopRequested && !_reacquireRequested) {
                    hr = captureClient.GetNextPacketSize(out uint nextFrames);
                    if (hr < 0) {
                        invalidated = IsDeviceInvalidated(hr);
                        return true;
                    }
                    if (nextFrames == 0)
                        break;

                    hr = captureClient.GetBuffer(out nint dataPtr, out uint framesToRead, out uint flags, out _, out _);
                    if (hr == AUDCLNT_S_BUFFER_EMPTY) {
                        captureClient.ReleaseBuffer(0);
                        break;
                    }
                    if (hr < 0) {
                        invalidated = IsDeviceInvalidated(hr);
                        return true;
                    }

                    try {
                        if (framesToRead > 0) {
                            int frameCount = (int)framesToRead;
                            if (monoScratch.Length < frameCount)
                                monoScratch = new float[Math.Max(frameCount, monoScratch.Length * 2)];

                            var monoSpan = monoScratch.AsSpan(0, frameCount);
                            if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == nint.Zero) {
                                monoSpan.Clear();
                            } else {
                                DownmixToMono(dataPtr, frameCount, format, monoSpan);
                            }

                            _onSamples(monoSpan, format.SampleRate);
                        }
                    } finally {
                        captureClient.ReleaseBuffer(framesToRead);
                    }
                }

                if (_reacquireRequested) {
                    invalidated = true;
                    return true;
                }

                _wakeEvent?.Wait(pollMs);
                if (_reacquireRequested) {
                    invalidated = true;
                    return true;
                }
            }

            return true;
        } catch {
            return false;
        } finally {
            if (mixFormatPtr != nint.Zero)
                Marshal.FreeCoTaskMem(mixFormatPtr);
            if (started && audioClient != null) {
                try {
                    audioClient.Stop();
                } catch {
                    // Ignore stop failures on invalidated devices.
                }
            }
            ReleaseCom(captureClient);
            ReleaseCom(audioClient);
            ReleaseCom(device);
        }
    }

    static bool IsDeviceInvalidated(int hr) =>
        hr is AUDCLNT_E_DEVICE_INVALIDATED or AUDCLNT_E_SERVICE_NOT_RUNNING or AUDCLNT_E_RESOURCES_INVALIDATED;

    static unsafe void DownmixToMono(nint dataPtr, int frames, in AudioStreamFormat format, Span<float> mono) {
        int channels = format.Channels;
        float invChannels = 1f / channels;
        byte* raw = (byte*)dataPtr;

        switch (format.Encoding) {
            case SampleEncoding.IeeeFloat32: {
                float* samples = (float*)raw;
                if (channels == 1) {
                    new ReadOnlySpan<float>(samples, frames).CopyTo(mono);
                    return;
                }
                if (channels == 2) {
                    for (int i = 0; i < frames; i++) {
                        int idx = i * 2;
                        mono[i] = (samples[idx] + samples[idx + 1]) * 0.5f;
                    }
                    return;
                }
                for (int i = 0; i < frames; i++) {
                    float sum = 0f;
                    int baseIdx = i * channels;
                    for (int c = 0; c < channels; c++)
                        sum += samples[baseIdx + c];
                    mono[i] = sum * invChannels;
                }
                break;
            }
            case SampleEncoding.Pcm16: {
                short* samples = (short*)raw;
                const float scale = 1f / 32768f;
                if (channels == 1) {
                    for (int i = 0; i < frames; i++)
                        mono[i] = samples[i] * scale;
                    return;
                }
                for (int i = 0; i < frames; i++) {
                    float sum = 0f;
                    int baseIdx = i * channels;
                    for (int c = 0; c < channels; c++)
                        sum += samples[baseIdx + c] * scale;
                    mono[i] = sum * invChannels;
                }
                break;
            }
            case SampleEncoding.Pcm24: {
                const float scale = 1f / 8388608f;
                int stride = format.BlockAlign;
                for (int i = 0; i < frames; i++) {
                    byte* framePtr = raw + i * stride;
                    float sum = 0f;
                    for (int c = 0; c < channels; c++) {
                        byte* p = framePtr + c * 3;
                        int val = p[0] | (p[1] << 8) | ((sbyte)p[2] << 16);
                        sum += val * scale;
                    }
                    mono[i] = sum * invChannels;
                }
                break;
            }
            case SampleEncoding.Pcm32: {
                int* samples = (int*)raw;
                const float scale = 1f / 2147483648f;
                for (int i = 0; i < frames; i++) {
                    float sum = 0f;
                    int baseIdx = i * channels;
                    for (int c = 0; c < channels; c++)
                        sum += samples[baseIdx + c] * scale;
                    mono[i] = sum * invChannels;
                }
                break;
            }
        }
    }

    static unsafe bool TryParseWaveFormat(nint ptr, out AudioStreamFormat format) {
        format = default;
        var wfx = Unsafe.ReadUnaligned<WaveFormatEx>((void*)ptr);
        if (wfx.Channels == 0 || wfx.SamplesPerSec == 0)
            return false;

        SampleEncoding encoding = SampleEncoding.Unsupported;
        if (wfx.FormatTag == WAVE_FORMAT_IEEE_FLOAT && wfx.BitsPerSample == 32) {
            encoding = SampleEncoding.IeeeFloat32;
        } else if (wfx.FormatTag == WAVE_FORMAT_PCM) {
            encoding = wfx.BitsPerSample switch {
                16 => SampleEncoding.Pcm16,
                24 => SampleEncoding.Pcm24,
                32 => SampleEncoding.Pcm32,
                _ => SampleEncoding.Unsupported
            };
        } else if (wfx.FormatTag == WAVE_FORMAT_EXTENSIBLE && wfx.CbSize >= 22) {
            var wfxe = Unsafe.ReadUnaligned<WaveFormatExtensible>((void*)ptr);
            if (wfxe.SubFormat == KsDataFormatSubtypeIeeeFloat && wfx.BitsPerSample == 32) {
                encoding = SampleEncoding.IeeeFloat32;
            } else if (wfxe.SubFormat == KsDataFormatSubtypePcm) {
                encoding = wfx.BitsPerSample switch {
                    16 => SampleEncoding.Pcm16,
                    24 => SampleEncoding.Pcm24,
                    32 => SampleEncoding.Pcm32,
                    _ => SampleEncoding.Unsupported
                };
            }
        }

        if (encoding == SampleEncoding.Unsupported)
            return false;

        format = new AudioStreamFormat((int)wfx.SamplesPerSec, wfx.Channels, wfx.BlockAlign, encoding);
        return true;
    }

    [SupportedOSPlatform("windows")]
    static void ReleaseCom(object? obj) {
        if (obj != null && Marshal.IsComObject(obj))
            Marshal.ReleaseComObject(obj);
    }

    enum SampleEncoding { Unsupported, IeeeFloat32, Pcm16, Pcm24, Pcm32 }
    readonly record struct AudioStreamFormat(int SampleRate, int Channels, int BlockAlign, SampleEncoding Encoding);

    const int COINIT_MULTITHREADED = 0x0;
    const uint CLSCTX_ALL = 0x17;
    const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
    const int AUDCLNT_S_BUFFER_EMPTY = 0x08890001;
    const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
    const int AUDCLNT_E_RESOURCES_INVALIDATED = unchecked((int)0x88890026);
    const int AUDCLNT_E_SERVICE_NOT_RUNNING = unchecked((int)0x88890010);

    const ushort WAVE_FORMAT_PCM = 0x0001;
    const ushort WAVE_FORMAT_IEEE_FLOAT = 0x0003;
    const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static readonly Guid KsDataFormatSubtypePcm = new("00000001-0000-0010-8000-00AA00389B71");
    static readonly Guid KsDataFormatSubtypeIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(nint pvReserved, int dwCoInit);

    [DllImport("ole32.dll")]
    static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);

    enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }
    enum AudioClientShareMode { Shared = 0, Exclusive = 1 }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormatEx {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort CbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormatExtensible {
        public WaveFormatEx Format;
        public ushort ValidBitsPerSample;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey {
        public Guid FmtId;
        public uint Pid;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out nint ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice {
        [PreserveSig] int Activate(in Guid iid, uint dwClsCtx, nint pActivationParams, out nint ppInterface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out nint ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out uint pdwState);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient {
        [PreserveSig] int Initialize(AudioClientShareMode shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, nint pFormat, nint audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(AudioClientShareMode shareMode, nint pFormat, out nint ppClosestMatch);
        [PreserveSig] int GetMixFormat(out nint ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(nint eventHandle);
        [PreserveSig] int GetService(in Guid riid, out nint ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient {
        [PreserveSig] int GetBuffer(out nint ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMNotificationClient {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string? pwstrDefaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
    }

    [ClassInterface(ClassInterfaceType.None)]
    sealed class NotificationClient(WasapiLoopbackCapture owner) : IMMNotificationClient {
        public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState) => 0;
        public int OnDeviceAdded(string pwstrDeviceId) => 0;
        public int OnDeviceRemoved(string pwstrDeviceId) => 0;

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? pwstrDefaultDeviceId) {
            if (flow == EDataFlow.eRender && role == ERole.eConsole)
                owner.RequestReacquire();
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) => 0;
    }
}
