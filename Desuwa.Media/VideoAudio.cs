using System.Runtime.InteropServices;

namespace Desuwa.Media;

// All calls belong to one playback worker. WinMM owns submitted buffers until
// WHDR_DONE or waveOutReset; it never calls managed code.
internal sealed unsafe partial class VideoAudio : IDisposable {
    internal const int SampleRate = 48_000;
    internal const int Channels = 2;
    internal const int MaxWriteFrames = 2048;
    const int SlotCount = 6;
    const int CapacityBytes = MaxWriteFrames * Channels * sizeof(short);
    const uint Done = 1;
    static readonly uint HeaderSize = (uint)sizeof(WaveHeader);

    sealed class Slot {
        internal WaveHeader* Header;
        internal int Frames;
        internal bool Prepared;
    }

    readonly Slot[] _slots;
    nint _output;

    VideoAudio(nint output, Slot[] slots) {
        _output = output;
        _slots = slots;
    }

    internal static VideoAudio? TryOpen() {
        if (!OperatingSystem.IsWindows())
            return null;

        var slots = new Slot[SlotCount];
        for (int i = 0; i < slots.Length; i++)
            slots[i] = new Slot();
        var format = new WaveFormat {
            Tag = 1, Channels = Channels, Rate = SampleRate, BytesPerSecond = SampleRate * Channels * sizeof(short),
            BlockAlign = Channels * sizeof(short), BitsPerSample = 16
        };
        if (WaveOutOpen(out var output, uint.MaxValue, &format, 0, 0, 0) != 0)
            return null;

        var audio = new VideoAudio(output, slots);
        bool opened = false;
        try {
            foreach (var slot in slots) {
                // Allocate header and its PCM payload together; neither moves while WinMM owns it.
                slot.Header = (WaveHeader*)NativeMemory.AllocZeroed((nuint)(sizeof(WaveHeader) + CapacityBytes));
                slot.Header->Data = (nint)(slot.Header + 1);
                slot.Header->Length = CapacityBytes;
                if (WaveOutPrepareHeader(output, slot.Header, HeaderSize) != 0)
                    return null;
                slot.Prepared = true;
            }
            opened = true;
            return audio;
        } finally {
            if (!opened)
                audio.Dispose();
        }
    }

    internal int PendingFrames {
        get {
            int frames = 0;
            foreach (var slot in _slots) {
                Reap(slot);
                frames += slot.Frames;
            }
            return frames;
        }
    }

    internal bool TryWrite(ReadOnlySpan<short> samples) {
        ObjectDisposedException.ThrowIf(_output == 0, this);
        if (samples.Length % Channels != 0 || samples.Length > MaxWriteFrames * Channels)
            throw new ArgumentOutOfRangeException(nameof(samples), "Expected up to 2048 complete stereo frames.");
        if (samples.IsEmpty)
            return true;

        foreach (var slot in _slots) {
            Reap(slot);
            if (slot.Frames != 0)
                continue;
            samples.CopyTo(new Span<short>((void*)slot.Header->Data, samples.Length));
            slot.Header->Length = (uint)(samples.Length * sizeof(short));
            var status = WaveOutWrite(_output, slot.Header, HeaderSize);
            if (status != 0)
                throw new InvalidOperationException($"waveOutWrite failed ({status}).");
            slot.Frames = samples.Length / Channels;
            return true;
        }
        return false;
    }

    static void Reap(Slot slot) {
        if (slot.Frames != 0 && (Volatile.Read(ref slot.Header->Flags) & Done) != 0)
            slot.Frames = 0;
    }

    internal bool SetPaused(bool paused) {
        ObjectDisposedException.ThrowIf(_output == 0, this);
        return (paused ? WaveOutPause(_output) : WaveOutRestart(_output)) == 0;
    }

    internal bool Reset() {
        ObjectDisposedException.ThrowIf(_output == 0, this);
        if (WaveOutReset(_output) != 0)
            return false;
        foreach (var slot in _slots)
            slot.Frames = 0;
        return true;
    }

    public void Dispose() {
        if (_output == 0)
            return;
        WaveOutReset(_output);
        foreach (var slot in _slots) {
            // Never free storage still owned by a driver, even if reset failed.
            if (slot.Prepared && WaveOutUnprepareHeader(_output, slot.Header, HeaderSize) != 0)
                continue;
            Free(slot);
        }
        if (WaveOutClose(_output) != 0)
            return;
        _output = 0;
        foreach (var slot in _slots)
            Free(slot);
    }

    static void Free(Slot slot) {
        NativeMemory.Free(slot.Header);
        slot.Header = null;
        slot.Prepared = false;
        slot.Frames = 0;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormat {
        internal ushort Tag;
        internal ushort Channels;
        internal uint Rate;
        internal uint BytesPerSecond;
        internal ushort BlockAlign;
        internal ushort BitsPerSample;
        internal ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHeader {
        internal nint Data;
        internal uint Length;
        internal uint BytesRecorded;
        internal nuint User;
        internal uint Flags;
        internal uint Loops;
        internal nint Next;
        internal nuint Reserved;
    }

    [LibraryImport("winmm.dll", EntryPoint = "waveOutOpen")]
    private static partial uint WaveOutOpen(out nint output, uint device, WaveFormat* format, nuint callback, nuint instance, uint flags);
    [LibraryImport("winmm.dll", EntryPoint = "waveOutPrepareHeader")]
    private static partial uint WaveOutPrepareHeader(nint output, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader")]
    private static partial uint WaveOutUnprepareHeader(nint output, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll", EntryPoint = "waveOutWrite")]
    private static partial uint WaveOutWrite(nint output, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll", EntryPoint = "waveOutPause")]
    private static partial uint WaveOutPause(nint output);
    [LibraryImport("winmm.dll", EntryPoint = "waveOutRestart")]
    private static partial uint WaveOutRestart(nint output);
    [LibraryImport("winmm.dll", EntryPoint = "waveOutReset")]
    private static partial uint WaveOutReset(nint output);
    [LibraryImport("winmm.dll", EntryPoint = "waveOutClose")]
    private static partial uint WaveOutClose(nint output);
}
