using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Mcp;

internal sealed record Frame(object Info, byte[]? Png);

internal sealed partial class Workspace {
    internal async Task<object> Render(int width, int height, bool image, int[]? crop, CancellationToken token,
        bool diagnostics = false, string? target = null) {
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || width * height > 16_777_216)
            throw new ArgumentException("Require 1–8192 per edge and at most 16 megapixels.");
        if (crop != null && (crop.Length != 4 || crop[0] < 0 || crop[1] < 0 || crop[2] < 1 || crop[3] < 1 ||
            crop[0] > width - crop[2] || crop[1] > height - crop[3]))
            throw new ArgumentException("Crop must be [x,y,width,height] within the frame.");

        using var services = new ScopedAssetServices(null, _assets, _prefabs);
        using var session = SceneSession.CreateIsolated(_serializer.Deserialize(Current), Registry, ScenePurpose.Preview, services);
        using var surface = session.CreateSurface("MCP");
        // LCD subpixel text loses glyph coverage on a transparent surface.
        TextOptions.SetTextRenderingMode(surface, TextRenderingMode.Antialias);
        var window = new Window {
            Width = width,
            Height = height,
            Content = surface,
            WindowDecorations = WindowDecorations.None,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent]
        };
        try {
            window.Show();
            for (int i = 0; ; i++) {
                await Task.Delay(40, token);
                window.UpdateLayout();
                if (surface.IsLoaded && SceneCoverService.Ready(surface)) break;
                if (diagnostics && i >= 24) break;
                if (i >= 124) throw new TimeoutException("Scene did not produce a ready frame within five seconds.");
            }
            if (diagnostics) return SceneFrame.Diagnostics(surface, _revision, target);
            var info = new { revision = _revision, width, height, crop, elements = SceneFrame.Measure(surface) };
            return new Frame(info, image ? Capture(window, surface, width, height, crop) : null);
        } finally {
            window.Content = null;
            window.Close();
        }
    }

    static byte[] Capture(Window window, SceneSurface surface, int width, int height, int[]? crop) {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        // Capture from the headless Skia compositor so compositor-only effects
        // (ExperimentalAcrylicBorder, BackdropEffect) render identically to a live window.
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        if (frame == null)
            return SceneFrame.Capture(surface, width, height, crop);
        using var output = new MemoryStream();
        if (crop == null && frame.PixelSize.Width == width && frame.PixelSize.Height == height) {
            frame.Save(output, PngBitmapEncoderOptions.Default);
            return output.ToArray();
        }
        var dstSize = crop == null ? new PixelSize(width, height) : new PixelSize(crop[2], crop[3]);
        double sx = frame.PixelSize.Width / (double)width;
        double sy = frame.PixelSize.Height / (double)height;
        var src = crop == null
            ? new Rect(0, 0, frame.PixelSize.Width, frame.PixelSize.Height)
            : new Rect(crop[0] * sx, crop[1] * sy, crop[2] * sx, crop[3] * sy);
        using var target = new RenderTargetBitmap(dstSize, new Vector(96, 96));
        using (var drawing = target.CreateDrawingContext())
        using (drawing.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            drawing.DrawImage(frame, src, new Rect(0, 0, dstSize.Width, dstSize.Height));
        target.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }
}
