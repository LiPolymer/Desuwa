using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Runtime;
using Desuwa.Graphics;

namespace Desuwa.Services;

internal static class SceneFrame {
    internal static object Measure(SceneSurface surface) => surface.Hosts.Select(host => {
        var rect = new Rect(host.Bounds.Size).TransformToAABB(host.TransformToVisual(surface) ?? Matrix.Identity);
        return new { host.Context.Element.Id, host.Context.Element.Name, rect.X, rect.Y, rect.Width, rect.Height };
    }).ToArray();

    internal static byte[] Capture(SceneSurface surface, int width, int height, int[]? crop = null, double scale = 1) {
        using var target = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96 * scale, 96 * scale));
        // LCD subpixel text loses glyph coverage on a transparent bitmap.
        var mode = TextOptions.GetTextRenderingMode(surface);
        try {
            TextOptions.SetTextRenderingMode(surface, TextRenderingMode.Antialias);
            GpuFrame.RenderSnapshot(target, surface);
        } finally {
            TextOptions.SetTextRenderingMode(surface, mode);
        }
        using var output = new MemoryStream();
        if (crop == null) target.Save(output, PngBitmapEncoderOptions.Default);
        else {
            using var region = new RenderTargetBitmap(new PixelSize(crop[2], crop[3]), new Vector(96, 96));
            using (var drawing = region.CreateDrawingContext())
                drawing.DrawImage(target, new Rect(crop[0], crop[1], crop[2], crop[3]), new Rect(0, 0, crop[2], crop[3]));
            region.Save(output, PngBitmapEncoderOptions.Default);
        }
        return output.ToArray();
    }
}
