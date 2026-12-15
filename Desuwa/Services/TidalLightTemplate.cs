using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Pattern;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal static class TidalLightTemplate {
    internal static SceneDocument Create() {
        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        var layout = (FreeArrangement)root.Arrangement;
        var bay = new ContainerElement { Name = "暮色海湾", IsLocked = true, Overflow = ContainerOverflow.Clip };
        root.Children.Add(bay);
        layout.GetPlacement(bay).SetFill();
        var layers = (FreeArrangement)bay.Arrangement;

        void Fill(Element layer) {
            bay.Children.Add(layer);
            layers.GetPlacement(layer).SetFill();
        }

        bay.Modifiers.Add(new BackgroundModifier {
            CornerRadius = 0,
            Brush = Vertical([Stop(0, "#102741"), Stop(.25, "#285174"), Stop(.385, "#88B2B5"),
                Stop(.46, "#F4AE85"), Stop(.50, "#FFD294"), Stop(1, "#FFD294")])
        });
        Fill(new PatternElement {
            Name = "天幕 · 网点", Pitch = 12, WeightPercent = 12, Color = Color.Parse("#32FFEACC"),
            Modifiers = { new FadeMaskModifier { Mask = Vertical([Stop(0, "#FFFFFF"), Stop(.42, "#00FFFFFF")]) } }
        });

        var sun = new ShapeElement {
            Name = "落日", Kind = ShapeKind.Ellipse,
            Fill = Vertical([Stop(0, "#FFFADA"), Stop(.62, "#FFE5A7"), Stop(1, "#FFBE93")])
        };
        bay.Children.Add(sun);
        var disc = layers.GetPlacement(sun);
        disc.Width = disc.Height = 172;
        disc.HorizontalPin = HorizontalPin.Center;
        disc.VerticalPin = VerticalPin.Center;
        disc.OffsetY = 6;

        // A normalized waterline meets the centered disc at every aspect ratio.
        Fill(new ShapeElement {
            Name = "海面", Kind = ShapeKind.Rectangle, CornerRadius = 0,
            Fill = Vertical([Stop(0, "#00DEA479"), Stop(.50, "#00DEA479"), Stop(.50, "#DEA479"),
                Stop(.57, "#638E98"), Stop(.76, "#27667E"), Stop(1, "#10324D")])
        });
        Fill(new PatternElement {
            Name = "波光 · 横线", Kind = PatternKind.Rules, Color = Color.Parse("#DBFFE4AD"),
            Pitch = 12, WeightPercent = 17,
            Modifiers = {
                new FadeMaskModifier { Mask = Vertical([Stop(.5, "#00FFFFFF"), Stop(.5, "#FFFFFF")]) },
                new FadeMaskModifier {
                    Mask = new RadialSpec([Stop(0, "#FFFFFF"), Stop(.5, "#6FFFFFFF"), Stop(1, "#00FFFFFF")],
                        new Point(.5, .5), new Point(.5, .5), .115, .40)
                }
            }
        });

        Fill(Coast("远岬",
            "M0 0 Q41 268 147 314 T276 389 L301 391 L338 429 L359 436 L377 460 L425 477 L454 521 L0 530 Z " +
            "M1000 128 Q949 344 862 333 Q792 324 754 395 L696 441 L657 441 L593 485 L563 508 L1000 515 Z " +
            "M0 1000 L0 880 Q200 844 398 924 T1000 824 V1000 Z",
            Vertical([Stop(0, "#233E59"), Stop(.40, "#466079"), Stop(.52, "#77657A"), Stop(.85, "#1C4058")])));
        Fill(Coast("近岸",
            "M0 0 Q34 400 109 421 L139 460 L183 475 L212 505 L297 540 L318 571 L95 600 " +
            "Q172 639 282 635 L341 682 L376 691 L408 725 Q275 763 0 804 Z " +
            "M1000 240 Q944 436 878 444 L790 520 L740 532 L690 546 L671 565 L955 601 " +
            "Q811 612 773 660 L728 668 L645 732 L592 754 L568 782 L1000 850 Z " +
            "M0 1000 H1000 V870 Q842 854 727 911 T462 955 Q190 924 0 886 Z",
            Vertical([Stop(.1, "#1C3851"), Stop(.61, "#183C50"), Stop(1, "#102237")])));

        var time = new ContainerElement { Name = "时间与日期", Overflow = ContainerOverflow.Clip };
        root.Children.Add(time);
        var frame = layout.GetPlacement(time);
        frame.Width = 340;
        frame.Height = 142;
        frame.HorizontalPin = HorizontalPin.Center;
        frame.VerticalPin = VerticalPin.Relative;
        frame.RelativeY = .105;
        AddClock("时刻", "HH:mm", 76, 0, FontWeight.Light);
        AddClock("日期", "MM'  /  'dd'    ·    'ddd", 16, 114, FontWeight.Medium);
        return new SceneDocument(root);

        void AddClock(string name, string format, double size, double top, FontWeight weight) {
            var clock = new ClockElement { Name = name, Format = format };
            clock.Modifiers.Add(new TypographyModifier {
                FontFamily = "Segoe UI", FontSize = size, FontWeight = weight,
                Foreground = new SolidSpec(Color.Parse("#FFF7E7"))
            });
            time.Children.Add(clock);
            var slot = ((FreeArrangement)time.Arrangement).GetPlacement(clock);
            slot.HorizontalPin = HorizontalPin.Center;
            slot.Top = top;
        }
    }

    static ShapeElement Coast(string name, string path, BrushSpec fill) => new() {
        Name = name, Kind = ShapeKind.CustomPath, PathData = path, PathStretch = Stretch.Fill, Fill = fill
    };

    static ColorStop Stop(double offset, string color) => new(offset, Color.Parse(color));
    static LinearSpec Vertical(ImmutableArray<ColorStop> stops) => new(stops, new Point(.5, 0), new Point(.5, 1));
}
