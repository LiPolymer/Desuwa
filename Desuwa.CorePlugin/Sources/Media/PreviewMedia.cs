using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Modifiers.Motion;
using Desuwa.Framework.Elements;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Sources.Media;

// A gallery session owns its still frames. No decoder or frame buffer is shared with the desktop.
public sealed class PreviewMedia : IDisposable {
    readonly List<Still> _stills = [];
    bool _playingVideo;

    internal PreviewMedia() { }

    static PreviewMedia For(IServiceProvider services) => (PreviewMedia)services.GetService(typeof(PreviewMedia))!;

    public static bool HasMotion(Element element) {
        if (!element.IsEnabled)
            return false;
        if (element is ClockElement or VideoElement or SlideshowElement || element is ImageElement image && MayAnimate(image))
            return true;
        if (element.Modifiers.Any(m => m.IsEnabled && m is FloatModifier or RotateModifier or ParallaxModifier or CursorSpotlightModifier))
            return true;
        return element is IContainer container && container.Children.Any(HasMotion);
    }

    static bool MayAnimate(ImageElement image) {
        var extension = Path.GetExtension(image.Path);
        return image.IsPlaying && (extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase));
    }

    internal static Control Image(ImageElement image, ElementContext context) {
        if (context.Purpose == ScenePurpose.Preview && MayAnimate(image))
            return new ImageView();
        return For(context.Services).Add(PreviewFrame.ImageAsync, image.Path, image.Stretch, image.AlignmentX, image.AlignmentY);
    }

    internal static Control Slideshow(SlideshowElement slideshow, ElementContext context) =>
        context.Purpose == ScenePurpose.Preview ? new SlideshowView() : For(context.Services).Add(
            PreviewFrame.SlideshowAsync, slideshow.FolderPath, slideshow.Stretch, slideshow.AlignmentX, slideshow.AlignmentY);

    internal static Control Video(VideoElement video, ElementContext context) {
        var media = For(context.Services);
        if (context.Purpose == ScenePurpose.Preview && !media._playingVideo && !string.IsNullOrWhiteSpace(video.Path)) {
            media._playingVideo = true;
            return new VideoView();
        }
        return media.Add(PreviewFrame.VideoAsync, video.Path, video.Stretch, video.AlignmentX, video.AlignmentY);
    }

    Control Add(Func<string, CancellationToken, Task<Bitmap>> load, string path, Stretch stretch, AlignmentX x, AlignmentY y) {
        var still = new Still(load, path, stretch, x, y);
        _stills.Add(still);
        return still;
    }

    public static async Task LoadAsync(SceneSession session, CancellationToken token) {
        foreach (var still in For(session.Services)._stills) {
            token.ThrowIfCancellationRequested();
            await still.LoadAsync(token);
        }
    }

    public void Dispose() {
        foreach (var still in _stills)
            still.Frame?.Dispose();
        _stills.Clear();
    }

    sealed class Still(Func<string, CancellationToken, Task<Bitmap>> load, string path,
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
