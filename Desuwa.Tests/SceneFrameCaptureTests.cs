using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using Avalonia.Styling;
using Desuwa.CorePlugin;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Hover;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Graphics;
using Desuwa.Services;
using SkiaSharp;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class SceneFrameCaptureTests {
    static bool _skiaInitialized;

    static void EnsureSkia() {
        if (_skiaInitialized) return;
        SkiaPlatform.Initialize();
        _skiaInitialized = true;
    }

    [Element("marker", "Marker", "Test")]
    sealed class MarkerElement : Element;

    sealed class MarkerPlugin : IPlugin {
        public string Id => "test.capture.marker";
        public void Register(PluginBuilder builder) =>
            builder.Element<MarkerElement>().View(static (_, _) => new Border { Background = Brushes.Lime });
    }

    static PluginRegistry CreateRegistry() {
        var loader = new PluginLoader();
        loader.Load(new DesuwaFrameworkPlugin());
        loader.Load(new CorePlugin.CorePlugin(TimeProvider.System));
        loader.Load(new MarkerPlugin());
        return loader.Registry;
    }

    internal static void InstallScrollTemplate(SceneSurface surface) {
        surface.Styles.Add(new Style(x => x.OfType<ScrollViewer>()) {
            Setters = {
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ScrollViewer>((owner, scope) => {
                    var presenter = new ScrollContentPresenter {
                        Name = "PART_ContentPresenter",
                        Content = owner.Content
                    };
                    presenter.UpdateChild();
                    scope.Register(presenter.Name, presenter);
                    return presenter;
                }))
            }
        });
    }

    static void LayoutSurface(SceneSurface surface, double width, double height) {
        InstallScrollTemplate(surface);
        var size = new Size(width, height);
        surface.Measure(size);
        surface.Arrange(new Rect(size));
        surface.Measure(size);
        surface.Arrange(new Rect(size));
    }

    static (int MinX, int MinY, int MaxX, int MaxY, int Count) FindColorBounds(byte[] png, Func<SKColor, bool> match, out int width, out int height) {
        using var bitmap = SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        width = bitmap.Width;
        height = bitmap.Height;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, count = 0;
        for (int y = 0; y < bitmap.Height; y++) {
            for (int x = 0; x < bitmap.Width; x++) {
                if (!match(bitmap.GetPixel(x, y))) continue;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
                count++;
            }
        }
        return (minX, minY, maxX, maxY, count);
    }

    static void AssertBoundsNear((int MinX, int MinY, int MaxX, int MaxY, int Count) actual,
        double expX0, double expY0, double expX1, double expY1, int tolerance = 2) {
        Assert.True(actual.Count > 0, "Expected marker pixels were clipped away or not rendered.");
        Assert.InRange(actual.MinX, expX0 - tolerance, expX0 + tolerance);
        Assert.InRange(actual.MinY, expY0 - tolerance, expY0 + tolerance);
        Assert.InRange(actual.MaxX, expX1 - tolerance, expX1 + tolerance);
        Assert.InRange(actual.MaxY, expY1 - tolerance, expY1 + tolerance);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.9375)]
    [InlineData(0.5)]
    public void CapturePreservesBoxShadowDescendantCoordinatesAcrossScales(double scale) {
        EnsureSkia();
        const double SurfW = 2560.0 / 1.5; // 1706.6667 DIP (150% DPI display)
        const double SurfH = 1600.0 / 1.5; // 1066.6667 DIP
        const double CardX = 1200, CardY = 200, CardW = 400, CardH = 240;
        const double InnerX = 40, InnerY = 40, InnerW = 320, InnerH = 160;

        var registry = CreateRegistry();
        var root = registry.Create<ContainerElement>();
        registry.SelectArrangement(root, registry[registry.Create<FreeArrangement>()]);

        var card = registry.Create<ContainerElement>();
        registry.SelectArrangement(card, registry[registry.Create<FreeArrangement>()]);
        card.Modifiers.Add(new ShadowModifier {
            Color = Color.FromArgb(160, 0, 0, 0),
            BlurRadius = 18,
            OffsetY = 6,
            BoxShadow = true,
            CornerRadius = 4
        });
        card.Modifiers.Add(new ClipModifier { Shape = ClipShape.RoundedRect, CornerRadius = 4 });
        card.Modifiers.Add(new HoverTransformModifier { Scale = 1.02, LiftY = -2, TiltAngle = 3, Smoothness = 16 });

        var inner = registry.Create<MarkerElement>();
        card.Children.Add(inner);
        var innerPlace = ((FreeArrangement)card.Arrangement).GetPlacement(inner);
        innerPlace.Left = InnerX;
        innerPlace.Top = InnerY;
        innerPlace.Width = InnerW;
        innerPlace.Height = InnerH;

        root.Children.Add(card);
        var cardPlace = ((FreeArrangement)root.Arrangement).GetPlacement(card);
        cardPlace.Left = CardX;
        cardPlace.Top = CardY;
        cardPlace.Width = CardW;
        cardPlace.Height = CardH;

        var doc = new SceneDocument(root);
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface("CaptureTest");
        LayoutSurface(surface, SurfW, SurfH);

        int outW = (int)Math.Ceiling(SurfW * scale);
        int outH = (int)Math.Ceiling(SurfH * scale);
        var png = SceneFrame.Capture(surface, outW, outH, scale: scale);

        var innerHost = surface.FindHost(inner.Id)!;
        var cardHost = surface.FindHost(card.Id)!;
        Assert.True(innerHost.Bounds.Width > 0, $"innerHost.Bounds={innerHost.Bounds}, cardHost.Bounds={cardHost.Bounds}, root.Bounds={surface.Root.Host.Bounds}");
        var bounds = FindColorBounds(png, static c => c.Green > 180 && c.Red < 80 && c.Blue < 80, out int w, out int h);
        Assert.Equal(outW, w);
        Assert.Equal(outH, h);

        double gX0 = CardX + InnerX;
        double gY0 = CardY + InnerY;
        double gX1 = gX0 + InnerW - 1;
        double gY1 = gY0 + InnerH - 1;
        AssertBoundsNear(bounds, gX0 * scale, gY0 * scale, gX1 * scale, gY1 * scale);
    }

    [Fact]
    public void CaptureSupportsScaledCropAndCoverSourceRect() {
        EnsureSkia();
        const double SurfW = 2560.0 / 1.5;
        const double SurfH = 1600.0 / 1.5;
        const double CardX = 1100, CardY = 300, CardW = 300, CardH = 200;
        const double InnerX = 30, InnerY = 30, InnerW = 240, InnerH = 140;

        var registry = CreateRegistry();
        var root = registry.Create<ContainerElement>();
        registry.SelectArrangement(root, registry[registry.Create<FreeArrangement>()]);

        var card = registry.Create<ContainerElement>();
        registry.SelectArrangement(card, registry[registry.Create<FreeArrangement>()]);
        card.Modifiers.Add(new ShadowModifier { BlurRadius = 16, OffsetY = 4, BoxShadow = true, CornerRadius = 4 });

        var inner = registry.Create<MarkerElement>();
        card.Children.Add(inner);
        var ip = ((FreeArrangement)card.Arrangement).GetPlacement(inner);
        ip.Left = InnerX;
        ip.Top = InnerY;
        ip.Width = InnerW;
        ip.Height = InnerH;

        root.Children.Add(card);
        var cp = ((FreeArrangement)root.Arrangement).GetPlacement(card);
        cp.Left = CardX;
        cp.Top = CardY;
        cp.Width = CardW;
        cp.Height = CardH;

        var doc = new SceneDocument(root);
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface("CropCoverTest");
        LayoutSurface(surface, SurfW, SurfH);

        double gX0 = CardX + InnerX, gY0 = CardY + InnerY;
        double gX1 = gX0 + InnerW - 1, gY1 = gY0 + InnerH - 1;

        // Scaled + cropped capture
        const double scale = 0.5;
        int scaledW = (int)Math.Ceiling(SurfW * scale);
        int scaledH = (int)Math.Ceiling(SurfH * scale);
        int[] crop = [500, 100, 300, 200];
        var croppedPng = SceneFrame.Capture(surface, scaledW, scaledH, crop: crop, scale: scale);
        var croppedBounds = FindColorBounds(croppedPng, static c => c.Green > 180 && c.Red < 80 && c.Blue < 80, out int cw, out int ch);
        Assert.Equal(300, cw);
        Assert.Equal(200, ch);
        AssertBoundsNear(croppedBounds,
            gX0 * scale - crop[0], gY0 * scale - crop[1],
            gX1 * scale - crop[0], gY1 * scale - crop[1]);

        // Cover thumbnail capture (same sourceRect path as SceneCoverService.Capture)
        var coverPng = SceneFrame.Capture(surface, 768, 480, sourceRect: new Rect(0, 0, SurfW, SurfH));
        Assert.True(SceneCoverService.IsPng(coverPng));
        var coverBounds = FindColorBounds(coverPng, static c => c.Green > 180 && c.Red < 80 && c.Blue < 80, out int kw, out int kh);
        Assert.Equal(768, kw);
        Assert.Equal(480, kh);
        double sx = 768.0 / SurfW, sy = 480.0 / SurfH;
        AssertBoundsNear(coverBounds, gX0 * sx, gY0 * sy, gX1 * sx, gY1 * sy);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.5)]
    public void GpuFrameRenderSnapshotAvoidsNon96DpiBoxShadowShift(double scale) {
        EnsureSkia();
        const int W = 800, H = 600;
        const int BoxX = 400, BoxY = 250, BoxW = 200, BoxH = 120;

        var canvas = new Canvas { Width = W, Height = H, Background = Brushes.Black };
        var card = new Border {
            Width = BoxW,
            Height = BoxH,
            CornerRadius = new CornerRadius(4),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 18, OffsetY = 6, Color = Colors.Blue }),
            Child = new Border {
                Width = BoxW,
                Height = BoxH,
                Background = Brushes.DarkRed,
                Child = new Border { Margin = new Thickness(20), Background = Brushes.Lime }
            }
        };
        Canvas.SetLeft(card, BoxX);
        Canvas.SetTop(card, BoxY);
        canvas.Children.Add(card);
        canvas.Measure(new Size(W, H));
        canvas.Arrange(new Rect(0, 0, W, H));

        int outW = (int)Math.Ceiling(W * scale);
        int outH = (int)Math.Ceiling(H * scale);
        using var target = new RenderTargetBitmap(new PixelSize(outW, outH), new Vector(96 * scale, 96 * scale));
        GpuFrame.RenderSnapshot(target, canvas);

        using var ms = new MemoryStream();
        target.Save(ms, PngBitmapEncoderOptions.Default);
        var bounds = FindColorBounds(ms.ToArray(), static c => c.Green > 180 && c.Red < 80 && c.Blue < 80, out int w, out int h);
        Assert.Equal(outW, w);
        Assert.Equal(outH, h);
        AssertBoundsNear(bounds,
            (BoxX + 20) * scale, (BoxY + 20) * scale,
            (BoxX + BoxW - 20) * scale - 1, (BoxY + BoxH - 20) * scale - 1);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public void AcrylicLayerRendersBackdropBlurAndTintDuringSnapshotOnly(double scale) {
        EnsureSkia();
        const int W = 400, H = 200;
        var canvas = new Canvas { Width = W, Height = H, Background = Brushes.Black };
        for (int x = 0; x < W; x += 20) {
            var stripe = new Border { Width = 10, Height = H, Background = Brushes.White };
            Canvas.SetLeft(stripe, x);
            canvas.Children.Add(stripe);
        }

        var acrylic = BrushSurface.CreateAcrylicLayer(new CornerRadius(8));
        BrushSurface.ApplyAcrylic(acrylic, new AcrylicSpec(Color.FromRgb(20, 60, 180), 0.55, 0.45, Colors.Red));
        acrylic.Width = 200;
        acrylic.Height = 120;
        Canvas.SetLeft(acrylic, 100);
        Canvas.SetTop(acrylic, 40);
        canvas.Children.Add(acrylic);
        canvas.Measure(new Size(W, H));
        canvas.Arrange(new Rect(0, 0, W, H));

        int outW = (int)Math.Ceiling(W * scale);
        int outH = (int)Math.Ceiling(H * scale);
        using var target = new RenderTargetBitmap(new PixelSize(outW, outH), new Vector(96 * scale, 96 * scale));
        GpuFrame.RenderSnapshot(target, canvas);

        using var ms = new MemoryStream();
        target.Save(ms, PngBitmapEncoderOptions.Default);
        using var bmp = SKBitmap.Decode(ms.ToArray());
        Assert.NotNull(bmp);

        int x0 = (int)(130 * scale), x1 = (int)(270 * scale), y = (int)(100 * scale);
        int gMin = 255, gMax = 0;
        long rSum = 0, gSum = 0, bSum = 0;
        int n = 0;
        for (int x = x0; x < x1; x++) {
            var c = bmp.GetPixel(x, y);
            rSum += c.Red; gSum += c.Green; bSum += c.Blue; n++;
            if (c.Green < gMin) gMin = c.Green;
            if (c.Green > gMax) gMax = c.Green;
        }

        // Backdrop stripes must be blurred (raw contrast is 255) and tinted blue (never transparent or red fallback).
        Assert.True(gMax - gMin < 100, $"Expected blurred backdrop contrast < 100, got {gMax - gMin}.");
        Assert.True(bSum / n > rSum / n + 20, $"Expected blue acrylic tint, got avg RGB=({rSum / n},{gSum / n},{bSum / n}).");

        // Outside GpuFrame.RenderSnapshot, AcrylicLayer.Render must remain a no-op so live compositor output is unchanged.
        using var direct = new RenderTargetBitmap(new PixelSize(W, H), new Vector(96, 96));
        direct.Render(canvas);
        using var directMs = new MemoryStream();
        direct.Save(directMs, PngBitmapEncoderOptions.Default);
        using var directBmp = SKBitmap.Decode(directMs.ToArray());
        int rawMin = 255, rawMax = 0;
        for (int x = 130; x < 270; x++) {
            var c = directBmp.GetPixel(x, 100);
            if (c.Green < rawMin) rawMin = c.Green;
            if (c.Green > rawMax) rawMax = c.Green;
        }
        Assert.Equal(255, rawMax - rawMin);
    }
}
