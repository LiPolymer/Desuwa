using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Scene;
using Desuwa.Graphics;
using Desuwa.Services;

namespace Desuwa.Mcp;

internal sealed record Frame(object Info, byte[]? Png);

internal sealed partial class Workspace {
    internal async Task<object> Render(int width, int height, bool image, int[]? crop, CancellationToken token) {
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || width * height > 16_777_216)
            throw new ArgumentException("Require 1–8192 per edge and at most 16 megapixels.");
        if (crop != null && (crop.Length != 4 || crop[0] < 0 || crop[1] < 0 || crop[2] < 1 || crop[3] < 1 ||
            crop[0] > width - crop[2] || crop[1] > height - crop[3]))
            throw new ArgumentException("Crop must be [x,y,width,height] within the frame.");

        using var services = new ScopedAssetServices(null, _assets, _prefabs);
        using var session = new SceneSession(_serializer.Deserialize(Current), Registry, ScenePurpose.Preview, services);
        using var surface = session.CreateSurface("MCP");
        var window = new Window { Width = width, Height = height, Content = surface, WindowDecorations = WindowDecorations.None };
        try {
            window.Show();
            for (int i = 0; ; i++) {
                await Task.Delay(40, token);
                window.UpdateLayout();
                if (surface.IsLoaded && SceneCoverService.Ready(surface)) break;
                if (i >= 124) throw new TimeoutException("Scene did not produce a ready frame within five seconds.");
            }
            var elements = surface.Hosts.Select(host => {
                var rect = new Rect(host.Bounds.Size).TransformToAABB(host.TransformToVisual(surface) ?? Matrix.Identity);
                return new { host.Context.Element.Id, host.Context.Element.Name, rect.X, rect.Y, rect.Width, rect.Height };
            }).ToArray();
            var info = new { revision = _revision, width, height, crop, elements };
            if (!image) return new Frame(info, null);
            using var target = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            GpuFrame.RenderSnapshot(target, surface);
            using var output = new MemoryStream();
            if (crop == null) target.Save(output, PngBitmapEncoderOptions.Default);
            else {
                using var region = new RenderTargetBitmap(new PixelSize(crop[2], crop[3]), new Vector(96, 96));
                using (var drawing = region.CreateDrawingContext())
                    drawing.DrawImage(target, new Rect(crop[0], crop[1], crop[2], crop[3]), new Rect(0, 0, crop[2], crop[3]));
                region.Save(output, PngBitmapEncoderOptions.Default);
            }
            return new Frame(info, output.ToArray());
        } finally {
            window.Content = null;
            window.Close();
        }
    }
}
