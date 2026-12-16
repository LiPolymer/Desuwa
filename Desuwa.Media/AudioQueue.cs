using System.Diagnostics;
using FFmpeg.AutoGen;

namespace Desuwa.Media;

// Device lead is kept small; settings changes never leave a long tail of old PCM.
internal sealed unsafe class AudioQueue(VideoAudio device) : IDisposable {
    const int PendingLimit = 12;
    const double MaxLead = .125;
    readonly FfmpegAudio _converter = new();
    readonly Queue<Block> _pending = new(PendingLimit);
    bool _disabled, _paused;
    VideoSettings? _settings;

    sealed class Block(double start, short[] pcm) {
        internal readonly double Start = start;
        internal readonly short[] Pcm = pcm;
        internal int Offset;
        internal int Frames => Pcm.Length / VideoAudio.Channels;
    }

    internal static AudioQueue? TryOpen() {
        if (VideoAudio.TryOpen() is not { } audio)
            return null;
        try {
            return new AudioQueue(audio);
        } catch {
            audio.Dispose();
            throw;
        }
    }
    internal bool Full => _pending.Count >= PendingLimit;
    internal bool Drained => _disabled || _pending.Count == 0 && device.PendingFrames == 0;

    internal bool NeedsData() {
        if (_disabled || Full)
            return false;

        int bufferedFrames = device.PendingFrames;
        foreach (var block in _pending)
            bufferedFrames += block.Frames - block.Offset;
        return bufferedFrames < MaxLead * VideoAudio.SampleRate;
    }

    internal void Apply(VideoSettings settings, bool paused) {
        if (_disabled)
            return;
        if (_settings != null && (settings.Muted != _settings.Value.Muted || settings.Speed != _settings.Value.Speed
            || (settings.Volume == 0) != (_settings.Value.Volume == 0)))
            Clear();
        _settings = settings;
        if (!_disabled && _paused != paused) {
            _paused = paused;
            if (!device.SetPaused(paused))
                Disable("无法切换音频设备暂停状态。");
        }
    }

    internal void Convert(AVFrame* frame, double time, double speed) {
        if (!_disabled)
            _converter.Convert(frame, time, speed, Enqueue);
    }

    internal void Finish() {
        if (!_disabled)
            _converter.Finish(Enqueue);
    }

    void Enqueue(double time, short[] data) {
        if (!Full && data.Length != 0)
            _pending.Enqueue(new Block(time, data));
    }

    internal void Pump(double position, double speed, double volume) {
        if (_disabled || _paused)
            return;
        Span<short> scaled = stackalloc short[VideoAudio.MaxWriteFrames * VideoAudio.Channels];
        try {
            while (_pending.TryPeek(out var block)) {
                double deviceLead = (double)device.PendingFrames / VideoAudio.SampleRate;
                double blockTime = block.Start + (double)block.Offset / VideoAudio.SampleRate * speed;
                // Existing buffers start immediately. Do not queue distant audio ahead
                // of the media clock; trim only when a seek or stall made samples late.
                if (deviceLead >= MaxLead || blockTime > position + (deviceLead + .015) * speed)
                    return;
                if (blockTime < position - .05 * speed) {
                    int stale = (int)Math.Min(block.Frames - block.Offset, (position - blockTime) / speed * VideoAudio.SampleRate);
                    block.Offset += stale;
                }
                int frames = Math.Min(VideoAudio.MaxWriteFrames, block.Frames - block.Offset);
                if (frames != 0) {
                    int count = frames * VideoAudio.Channels;
                    var samples = block.Pcm.AsSpan(block.Offset * VideoAudio.Channels, count);
                    for (int i = 0; i < samples.Length; i++)
                        scaled[i] = (short)Math.Round(samples[i] * volume);
                    if (!device.TryWrite(scaled[..count]))
                        return;
                    block.Offset += frames;
                }
                if (block.Offset == block.Frames)
                    _pending.Dequeue();
            }
        } catch (InvalidOperationException ex) {
            Disable(ex.Message);
        }
    }

    internal void Clear() {
        if (_disabled)
            return;
        _pending.Clear();
        _converter.Reset();
        if (!device.Reset() || _paused && !device.SetPaused(true))
            Disable("无法重置音频设备。");
    }

    void Disable(string message) {
        Trace.TraceWarning("FFmpeg audio output stopped: {0}", message);
        _disabled = true;
        _pending.Clear();
        device.Dispose();
    }

    public void Dispose() {
        device.Dispose();
        _converter.Dispose();
    }
}
