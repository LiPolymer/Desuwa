using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Runtime;
using Desuwa.Graphics;

namespace Desuwa.Services;

internal static class SceneFrame {
    internal const string DiagnosticsHelp = "Current runtime issues, including SkSL compilation and media errors. Filter by element GUID or exact name, or omit target for all. Locations are 1-based when available. ready=false can indicate pending media.";

    internal static object Diagnostics(SceneSurface surface, long revision, string? target) => new {
        revision, ready = SceneCoverService.Ready(surface), diagnostics = SceneDiagnostics.Collect(surface, target)
    };

    internal static object Measure(SceneSurface surface) => surface.Hosts.Select(host => {
        var rect = new Rect(host.Bounds.Size).TransformToAABB(host.TransformToVisual(surface) ?? Matrix.Identity);
        return new { host.Context.Element.Id, host.Context.Element.Name, rect.X, rect.Y, rect.Width, rect.Height };
    }).ToArray();

    internal static byte[] Capture(SceneSurface surface, int width, int height, int[]? crop = null, double scale = 1, Rect? sourceRect = null) {
        if (scale <= 0 || !double.IsFinite(scale))
            throw new ArgumentOutOfRangeException(nameof(scale));
        var source = sourceRect ?? new Rect(0, 0, width / scale, height / scale);
        var fullSize = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(source.Right)),
            Math.Max(1, (int)Math.Ceiling(source.Bottom)));
        bool direct = crop == null && source.X == 0 && source.Y == 0 &&
            fullSize.Width == width && fullSize.Height == height &&
            Math.Abs(source.Width - width) < 1e-6 && Math.Abs(source.Height - height) < 1e-6;

        // Rasterize at 96 DPI (1:1 DIP) so Avalonia's DrawingContextImpl has no _postTransform
        // (avoids Avalonia #22834 where BoxShadow double-scales descendants), then scale/crop once.
        using var full = new RenderTargetBitmap(direct ? new PixelSize(width, height) : fullSize, new Vector(96, 96));
        // LCD subpixel text loses glyph coverage on a transparent bitmap.
        var mode = TextOptions.GetTextRenderingMode(surface);
        try {
            TextOptions.SetTextRenderingMode(surface, TextRenderingMode.Antialias);
            GpuFrame.RenderSnapshot(full, surface);
        } finally {
            TextOptions.SetTextRenderingMode(surface, mode);
        }

        using var output = new MemoryStream();
        if (direct) {
            full.Save(output, PngBitmapEncoderOptions.Default);
            return output.ToArray();
        }

        Rect src;
        PixelSize dstSize;
        if (crop == null) {
            src = source;
            dstSize = new PixelSize(width, height);
        } else {
            double sx = source.Width / width;
            double sy = source.Height / height;
            src = new Rect(source.X + crop[0] * sx, source.Y + crop[1] * sy, crop[2] * sx, crop[3] * sy);
            dstSize = new PixelSize(crop[2], crop[3]);
        }

        using var result = new RenderTargetBitmap(dstSize, new Vector(96, 96));
        using (var drawing = result.CreateDrawingContext())
        using (drawing.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            drawing.DrawImage(full, src, new Rect(0, 0, dstSize.Width, dstSize.Height));
        result.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }
}
