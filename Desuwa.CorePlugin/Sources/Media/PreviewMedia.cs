using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Sources.Media;

// A gallery session owns its still frames. No decoder or frame buffer is shared with the desktop.
public sealed class PreviewMedia : IDisposable {
    readonly List<Still> _stills = [];
    readonly Dictionary<ResourceReference, IImagePlayback?> _brushes = [];

    internal void IncludeBrush(ResourceReference source) => _brushes.TryAdd(source, null);
    internal Bitmap? BrushFrame(ResourceReference source) => _brushes.GetValueOrDefault(source)?.Bitmap;
    bool _playingVideo;

    internal PreviewMedia() { }

    static PreviewMedia For(IServiceProvider services) => services.Require<PreviewMedia>();

    internal static Control Media(MediaElement element, ElementContext context) {
        var preview = For(context.Services);
        var source = element.Source;
        if (context.Purpose == ScenePurpose.Preview && element.DynamicSource) return new MediaView();
        if (element.DynamicSource)
            context.BindDrivers(values => source = values.Get(MediaElement.SourceField, element.Source));
        bool video = MediaFiles.UsesVideo(source);
        if (context.Purpose == ScenePurpose.Preview && (video ? !preview._playingVideo : MediaFiles.MayAnimate(source))) {
            if (video) preview._playingVideo = true;
            return new MediaView();
        }
        var path = (source as FileReference).Resolve(context.Services);
        return preview.Add(video ? (file, token) => MediaFiles.ProbeVideoAsync(file, token, element.DisableAlpha)
            : PreviewFrame.ImageAsync, path, element.Stretch, element.AlignmentX, element.AlignmentY, element.InterpolationMode);
    }

    internal static Control Slideshow(SlideshowElement slideshow, ElementContext context) =>
        context.Purpose == ScenePurpose.Preview ? new SlideshowView() : For(context.Services).Add(
            slideshow.Source is { } source ? token => PreviewFrame.SlideshowAsync(source, context.Services, token) : null,
            slideshow.Stretch, slideshow.AlignmentX, slideshow.AlignmentY);

    Control Add(Func<string, CancellationToken, Task<Bitmap>> load, string? path, Stretch stretch, AlignmentX x, AlignmentY y,
        BitmapInterpolationMode interpolation = BitmapInterpolationMode.Unspecified) =>
        Add(string.IsNullOrWhiteSpace(path) ? null : token => load(path, token), stretch, x, y, interpolation);

    Control Add(Func<CancellationToken, Task<Bitmap>>? load, Stretch stretch, AlignmentX x, AlignmentY y,
        BitmapInterpolationMode interpolation = BitmapInterpolationMode.Unspecified) {
        var still = new Still(load, stretch, x, y);
        RenderOptions.SetBitmapInterpolationMode(still, interpolation);
        _stills.Add(still);
        return still;
    }

    public static async Task LoadAsync(SceneSession session, CancellationToken token) {
        var media = For(session.Services);
        foreach (var source in media._brushes.Keys.ToArray()) {
            if (media._brushes[source] != null) continue;
            media._brushes[source] = await session.Services.Require<IImageResourceService>().OpenAsync(source, token);
        }
        foreach (var still in media._stills) {
            token.ThrowIfCancellationRequested();
            await still.LoadAsync(token);
        }
    }

    public void Dispose() {
        foreach (var still in _stills)
            still.Frame?.Dispose();
        _stills.Clear();
        foreach (var player in _brushes.Values) player?.Dispose();
        _brushes.Clear();
    }

    sealed class Still(Func<CancellationToken, Task<Bitmap>>? load,
        Stretch stretch, AlignmentX x, AlignmentY y) : Control {
        internal Bitmap? Frame { get; private set; }

        internal async Task LoadAsync(CancellationToken token) {
            if (load != null) Frame = await load(token);
        }

        protected override Size MeasureOverride(Size availableSize) =>
            stretch.CalculateSize(availableSize, Frame?.Size ?? default);

        public override void Render(DrawingContext context) {
            if (Frame == null || Bounds.Width <= 0 || Bounds.Height <= 0)
                return;
            var size = stretch.CalculateSize(Bounds.Size, Frame.Size);
            double left = x switch { AlignmentX.Left => 0, AlignmentX.Right => 1, _ => 0.5 };
            double top = y switch { AlignmentY.Top => 0, AlignmentY.Bottom => 1, _ => 0.5 };
            using var clip = context.PushClip(new Rect(Bounds.Size));
            context.DrawImage(Frame, new Rect((Bounds.Width - size.Width) * left, (Bounds.Height - size.Height) * top,
                size.Width, size.Height));
        }
    }
}
