using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Elements.Typography;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources;
using Desuwa.CorePlugin.Sources.Audio;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin;

internal static class MusicCard {
    internal static SceneDocument Create(PluginRegistry registry) {
        var mint = Color.FromRgb(132, 243, 209);
        var ink = Color.FromRgb(17, 24, 36);
        var root = new ContainerElement { Name = "音乐卡片", Overflow = ContainerOverflow.Clip };
        Add(root, new ShapeElement {
            Name = "底色", CornerRadius = 24,
            Fill = new LinearSpec([new(0, Color.FromRgb(28, 62, 67)), new(1, ink)], new(0, 0), new(.9, 1)),
            Stroke = new SolidSpec(Color.FromArgb(32, 255, 255, 255)), StrokeThickness = 1
        }).SetFill();

        var sleeve = new ContainerElement { Name = "唱片", Overflow = ContainerOverflow.Clip };
        var beat = new TransformModifier();
        sleeve.Modifiers.Add(beat);
        sleeve.Modifiers.Add(new ClipModifier { CornerRadius = 16 });
        var square = Add(root, sleeve);
        square.Left = 20;
        square.VerticalPin = VerticalPin.Center;
        square.Width = square.Height = 120;
        Add(sleeve, new ShapeElement {
            Name = "封套", CornerRadius = 0,
            Fill = new LinearSpec([new(0, mint), new(1, Color.FromRgb(69, 108, 188))], new(0, 0), new(1, 1))
        }).SetFill();
        Add(sleeve, new ShapeElement {
            Name = "黑胶", Kind = ShapeKind.Ellipse,
            Fill = new LinearSpec([new(0, ink), new(.45, Color.FromRgb(58, 76, 97)), new(.62, ink)], new(0, 1), new(1, 0))
        }).SetFill(14);
        Add(sleeve, new ShapeElement { Name = "唱片标签", Kind = ShapeKind.Ellipse, Fill = new SolidSpec(mint) }).SetFill(44);
        Add(sleeve, new ShapeElement { Name = "轴孔", Kind = ShapeKind.Ellipse, Fill = new SolidSpec(ink) }).SetFill(57);
        var cover = new MediaElement { Name = "专辑封面", Stretch = Stretch.UniformToFill, ShowPlaceholder = false };
        Add(sleeve, cover).SetFill();

        Label("栏目", "MUSIC", 11, FontWeight.Bold, mint, -45, 18, 2);
        var title = Label("曲名", "暂无播放", 23, FontWeight.SemiBold, Colors.White, -14, 33);
        var artist = Label("艺术家", "系统媒体", 15, FontWeight.Normal, Color.FromRgb(179, 201, 210), 16, 23);

        // Coincident stops keep the edge sharp at any width, including 0% and 100%.
        var progress = new ShapeElement {
            Name = "播放进度", CornerRadius = 3,
            Fill = new LinearSpec([new(0, mint), new(0, Color.FromRgb(80, 107, 118))], new(0, .5), new(1, .5))
        };
        var brightness = new OpacityModifier { Opacity = .5 };
        progress.Modifiers.Add(brightness);
        Row(progress, 49, 5);

        var doc = new SceneDocument(root);
        var signals = new SceneSignals(doc, registry);
        foreach (var child in root.Children) signals.Collapse(child);
        var media = signals.Add("desuwa.core:media-session", x: 0, y: 0);
        signals.SetBase(media["title"], DriverValue.FromString(title.Text));
        signals.SetBase(media["artist"], DriverValue.FromString(artist.Text));
        signals.Connect(media["cover"], cover, MediaElement.SourceField.Id);
        signals.Connect(media["title"], title, TypographyElement.TextField.Id);
        signals.Connect(media["artist"], artist, TypographyElement.TextField.Id);
        foreach (var stop in progress.FillModel.Stops.Items)
            signals.Connect(media["progress"], stop, BrushStopModel.OffsetField.Id);

        var audio = registry.Create<AudioDriver>();
        audio.Bass = .4;
        audio.Gain = 1.6;
        var smooth = registry.Create<SmoothDriver<double>>();
        smooth.Time = .12;
        var pulse = signals.Add("律动", DriverValue.Zero, [audio, smooth], x: 0, y: 520);
        signals.Connect(pulse, beat, TransformModifier.ScaleField.Id,
            Number("multiply", .08), Number("add", .96), registry.Create<BroadcastDriver>());
        signals.Connect(pulse, brightness, OpacityModifier.OpacityField.Id, Number("multiply", .5), Number("add", .5));
        return doc;

        NumberDriver Number(string mode, double value) {
            var driver = registry.Create<NumberDriver>();
            driver.Mode = mode;
            driver.Value = value;
            return driver;
        }

        TypographyElement Label(string name, string text, double size, FontWeight weight, Color color,
            double offset, double height, double spacing = 0) {
            var label = new TypographyElement {
                Name = name, Text = text, TextAlignment = TextAlignment.Left, LetterSpacing = spacing,
                WrapText = false, Fill = new SolidSpec(color)
            };
            label.Modifiers.Add(new ClipModifier { CornerRadius = 0 });
            label.Modifiers.Add(new TypographyModifier { FontSize = size, FontWeight = weight });
            Row(label, offset, height);
            return label;
        }

        void Row(Element element, double offset, double height) {
            var slot = Add(root, element);
            slot.HorizontalPin = HorizontalPin.Stretch;
            slot.Left = 162;
            slot.Right = 24;
            slot.VerticalPin = VerticalPin.Center;
            slot.OffsetY = offset;
            slot.Height = height;
        }
    }

    static FreePlacement Add(ContainerElement parent, Element child) {
        parent.Children.Add(child);
        return ((FreeArrangement)parent.Arrangement).GetPlacement(child);
    }
}
