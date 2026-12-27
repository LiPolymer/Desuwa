using Avalonia.Media.Imaging;

namespace Desuwa.Framework.Assets;

/// <summary>Scene-scoped. Open and dispose on the UI thread. Each lease has an independent cursor.</summary>
public interface IImageResourceService {
    ValueTask<IImagePlayback?> OpenAsync(ResourceReference source, CancellationToken token = default);
}

/// <summary>The current bitmap is borrowed until the next frame notification or disposal.
/// Advance with elapsed scene time, not wall time, so hidden consumers can suspend playback.</summary>
public interface IImagePlayback : IDisposable {
    Bitmap Bitmap { get; }
    int FrameCount { get; }
    bool IsAnimated { get; }
    bool IsLooping { get; set; }
    event Action<long>? FrameReady;
    void Advance(TimeSpan elapsed, double speed = 1);
    TimeSpan Remaining(double speed = 1);
}
