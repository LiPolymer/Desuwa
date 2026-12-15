using System;
using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Typography;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

// The wallpaper listens to one scene variable, not three synchronized timelines.
internal static class NightfallTemplate {
    internal static SceneDocument Create() {
        var curve = new CallExpression("core.curve", ExpressionType.Number, [
            new InputUse("core.day", ExpressionType.Number),
            new CurveLiteral([Key(5, 1), Key(7, 0), Key(18, 0), Key(20, 1)])
        ]);
        var nightValue = new SceneVariable(Guid.NewGuid(), "夜色", curve);
        var nightRef = new VariableUse(nightValue.Id, ExpressionType.Number);
        var starsValue = new SceneVariable(Guid.NewGuid(), "星光",
            new CallExpression("core.multiply", ExpressionType.Number, [nightRef, nightRef]));
        var caption = new SceneVariable(Guid.NewGuid(), "夜航读数", new TextTemplate([
            new TextLiteral("夜航   /   "),
            new CallExpression("core.time", ExpressionType.Text, [new TextLiteral("HH:mm")]),
            new TextLiteral("   ·   "),
            new CallExpression("core.percent", ExpressionType.Text, [nightRef])
        ]));

        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        Fill(root, Landscape(false));
        var night = Landscape(true);
        // Fade both the gradient background and silhouette shapes.
        night.Modifiers.Insert(0, Opacity(nightRef));
        Fill(root, night);
        var stars = Stars();
        stars.IsLocked = true;
        stars.Modifiers.Add(Opacity(new VariableUse(starsValue.Id, ExpressionType.Number)));
        Fill(root, stars);

        var label = new TypographyElement {
            Name = "夜航读数", Text = "夜航", TextExpression = new VariableUse(caption.Id, ExpressionType.Text),
            LetterSpacing = 2, Fill = new SolidSpec(Color.Parse("#E9FFF8EA"))
        };
        label.Modifiers.Add(new TypographyModifier { FontSize = 15, FontWeight = FontWeight.Medium });
        root.Children.Add(label);
        var placement = ((FreeArrangement)root.Arrangement).GetPlacement(label);
        placement.HorizontalPin = HorizontalPin.Left;
        placement.VerticalPin = VerticalPin.Bottom;
        placement.Left = 32;
        placement.Bottom = 25;
        return new SceneDocument(root, [nightValue, starsValue, caption]);
    }

    static DayKey Key(int hour, double value) => new(new PropertyFrame(hour * 60), value, Smooth: true);

    static OpacityModifier Opacity(ExpressionNode expression) {
        var fade = new OpacityModifier();
        fade.Opacity.Bind(expression);
        return fade;
    }

    static ContainerElement Landscape(bool night) {
        var layer = new ContainerElement {
            Name = night ? "夜色" : "日光", IsLocked = !night, Overflow = ContainerOverflow.Clip
        };
        ColorStop Tint(double at, string dayColor, string nightColor) =>
            new(at, Color.Parse(night ? nightColor : dayColor));

        layer.Modifiers.Add(new BackgroundModifier {
            CornerRadius = 0,
            Brush = Vertical([Tint(0, "#85ACBE", "#0C1234"), Tint(.22, "#FFC49D", "#203766"),
                Tint(.48, "#FFECBC", "#5075A0"), Tint(.56, "#FFDBA6", "#77ACBE"),
                Tint(.56, "#F5BC94", "#386486"), Tint(.78, "#AC8191", "#1E375B"), Tint(1, "#575878", "#0A132D")])
        });

        var disc = new ShapeElement {
            Name = night ? "月" : "日", Kind = ShapeKind.Ellipse,
            Fill = Vertical([Tint(0, "#FFFFEC", "#F6FFF8"), Tint(1, "#FFEBBC", "#9EE3F3")])
        };
        layer.Children.Add(disc);
        var slot = ((FreeArrangement)layer.Arrangement).GetPlacement(disc);
        slot.HorizontalPin = HorizontalPin.Relative;
        slot.VerticalPin = VerticalPin.Relative;
        slot.RelativeX = .345;
        slot.RelativeY = .255;
        slot.Width = slot.Height = 124;

        Fill(layer, Cutout("远山",
            "M0 320 L85 347 140 308 172 342 210 351 258 415 272 410 310 435 353 407 370 413 " +
            "L465 309 501 328 583 206 625 232 652 285 667 277 723 324 817 241 859 255 947 312 1000 274 V560 H0 Z",
            Vertical([Tint(.24, "#BB7681", "#24335A"), Tint(.56, "#F7BD99", "#5A8BA2")])));
        Fill(layer, Cutout("雾岬",
            "M0 268 L122 410 143 397 182 445 235 460 257 485 310 506 367 524 395 514 415 494 439 499 " +
            "L510 438 541 435 598 381 627 396 728 337 751 341 824 284 873 328 913 314 1000 259 V563 H0 Z",
            Vertical([Tint(.3, "#815E7A", "#18213F"), Tint(.57, "#D78B83", "#39668A")])));
        Fill(layer, Cutout("倒影",
            "M318 579 H401 L370 583 H327 Z M333 598 H394 L411 602 H341 Z M318 616 H358 L374 619 H309 Z " +
            "M339 627 H385 L369 633 H332 Z M353 647 H377 L412 652 H368 Z M309 670 H368 L354 673 H326 Z " +
            "M335 692 H394 L348 696 H315 Z M359 714 H377 L381 717 H350 Z M304 743 H365 L340 749 H299 Z " +
            "M362 761 H403 L414 764 H372 Z M331 806 H375 L344 809 H323 Z M369 846 H430 L390 849 H357 Z",
            Vertical([Tint(.57, "#FFF2B7", "#A7E7EE"), Tint(.9, "#00FFE6AA", "#00A5E7F4")])));
        Fill(layer, Cutout("近岸",
            "M0 231 L57 375 76 381 102 431 142 464 177 475 210 520 278 551 340 571 110 599 178 629 236 651 " +
            "L267 680 0 740 Z M1000 145 L914 273 865 354 804 371 772 407 659 475 597 495 543 546 459 579 " +
            "L727 607 633 667 595 707 542 731 1000 771 Z M0 1000 V747 L65 764 97 790 178 823 244 890 " +
            "L303 918 460 967 541 951 634 890 735 883 792 822 855 826 1000 784 V1000 Z",
            Vertical([Tint(.28, "#413858", "#0C142E"), Tint(.59, "#87536B", "#1B3859"),
                Tint(.60, "#593E60", "#122440"), Tint(.85, "#362D4B", "#080F24")])));
        Fill(layer, Cutout("小舟",
            "M404 723 Q425 729 447 721 L440 733 H412 Z M425 651 V721 H426 V651 Z " +
            "M429 664 Q444 697 440 716 L429 718 Z M421 677 V716 L408 714 Z M415 741 H443 L425 744 H409 Z",
            Vertical([Tint(.65, "#FFF6DC", "#FFE5AD"), Tint(.72, "#FFDE94", "#FFD690"),
                Tint(.721, "#41314D", "#0A1233")])));
        return layer;
    }

    static ShapeElement Stars() => Cutout("星光",
                "M117 91 l1 6 3 2 -3 1 -1 7 -1 -7 -4 -1 4 -2 Z M90 192 h2 v3 h-2 Z M157 189 h1 v2 h-1 Z " +
                "M230 135 h2 v3 h-2 Z M266 58 h1 v2 h-1 Z M382 93 h2 v3 h-2 Z M420 210 h1 v2 h-1 Z " +
                "M473 172 l1 8 5 2 -5 2 -1 9 -1 -9 -5 -2 5 -2 Z M443 85 h1 v2 h-1 Z M544 72 h2 v3 h-2 Z " +
                "M624 144 h2 v3 h-2 Z M683 78 h1 v2 h-1 Z M731 116 h2 v3 h-2 Z M817 221 h1 v2 h-1 Z " +
                "M711 218 h2 v3 h-2 Z M843 55 h2 v3 h-2 Z M903 108 h1 v2 h-1 Z M973 82 h1 v2 h-1 Z",
                new SolidSpec(Color.Parse("#DBEEFFFC")));

    static void Fill(ContainerElement parent, Element element) {
        parent.Children.Add(element);
        ((FreeArrangement)parent.Arrangement).GetPlacement(element).SetFill();
    }

    // Two unfilled edge segments register all cutouts in one 1000 × 1000 view box.
    static ShapeElement Cutout(string name, string path, BrushSpec fill) => new() {
        Name = name, Kind = ShapeKind.CustomPath, PathData = $"M0 0 H1 M1000 1000 H999 {path}",
        PathStretch = Stretch.Fill, Fill = fill
    };

    static LinearSpec Vertical(ImmutableArray<ColorStop> stops) => new(stops, new Point(.5, 0), new Point(.5, 1));
}
