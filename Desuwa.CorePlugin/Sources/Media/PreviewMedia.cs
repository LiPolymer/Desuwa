using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.CorePlugin.Elements.Video;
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

    internal static Control Image(ImageElement image, ElementContext context) {
        bool driven = image.Drivers.Get(ImageElement.SourceField.Id).Count != 0;
        if (context.Purpose == ScenePurpose.Preview && (driven || (image.Activity & PresentationActivity.Animated) != 0))
            return new ImageView();
        var source = image.Source;
        if (driven) context.BindDrivers(values => source = values.Get(ImageElement.SourceField, image.Source));
        return For(context.Services).Add(PreviewFrame.ImageAsync, (source as FileReference).Resolve(context.Services), image.Stretch,
            image.AlignmentX, image.AlignmentY, image.InterpolationMode);
    }

    internal static Control Slideshow(SlideshowElement slideshow, ElementContext context) =>
        context.Purpose == ScenePurpose.Preview ? new SlideshowView() : For(context.Services).Add(
            PreviewFrame.SlideshowAsync, slideshow.Source.Resolve(context.Services), slideshow.Stretch, slideshow.AlignmentX, slideshow.AlignmentY);

    internal static Control Video(VideoElement video, ElementContext context) {
        var media = For(context.Services);
        var source = video.Source;
        if (video.Drivers.Get(VideoElement.SourceField.Id).Count != 0)
            context.BindDrivers(values => source = values.Get(VideoElement.SourceField, video.Source));
        var path = (source as FileReference).Resolve(context.Services);
        if (context.Purpose == ScenePurpose.Preview && !media._playingVideo && !string.IsNullOrWhiteSpace(path)) {
            media._playingVideo = true;
            return new VideoView();
        }
        bool disableAlpha = video.DisableAlpha;
        return media.Add((path, token) => MediaFiles.ProbeVideoAsync(path, token, disableAlpha),
            path, video.Stretch, video.AlignmentX, video.AlignmentY, video.InterpolationMode);
    }

    Control Add(Func<string, CancellationToken, Task<Bitmap>> load, string? path, Stretch stretch, AlignmentX x, AlignmentY y,
        BitmapInterpolationMode interpolation = BitmapInterpolationMode.Unspecified) {
        var still = new Still(load, path, stretch, x, y);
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

    sealed class Still(Func<string, CancellationToken, Task<Bitmap>> load, string? path,
        Stretch stretch, AlignmentX x, AlignmentY y) : Control {
        internal Bitmap? Frame { get; private set; }

        internal async Task LoadAsync(CancellationToken token) {
            if (!string.IsNullOrWhiteSpace(path))
                Frame = await load(path, token);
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
