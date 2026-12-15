using System;
using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Note;
using Desuwa.CorePlugin.Elements.SystemStats;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Motion;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

public enum SceneTemplate { GradientClock, FluidDashboard, Blank, TidalLight, Nightfall }

internal static class SceneTemplates {
    internal static (string Name, SceneDocument Document) Create(SceneTemplate template) => template switch {
        SceneTemplate.GradientClock => ("流光时钟", BuildGradientClock()),
        SceneTemplate.FluidDashboard => ("极简信息桌面", BuildFluidDashboard()),
        SceneTemplate.TidalLight => ("潮汐暮色", TidalLightTemplate.Create()),
        SceneTemplate.Nightfall => ("夜航", NightfallTemplate.Create()),
        SceneTemplate.Blank => ("空白画布", Blank()),
        _ => throw new ArgumentOutOfRangeException(nameof(template))
    };

    internal static SceneDocument Blank() => new(new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip });

    static SceneDocument BuildGradientClock() {
        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        var layout = (FreeArrangement)root.Arrangement;

        var backdrop = new ContainerElement {
            Name = "流光渐变背景",
            Overflow = ContainerOverflow.Clip,
            IsLocked = true
        };
        backdrop.Modifiers.Add(new BackgroundModifier {
            Brush = new LinearSpec(
                ImmutableArray.Create(
                    new ColorStop(0.0, Color.FromArgb(255, 13, 21, 56)),
                    new ColorStop(0.45, Color.FromArgb(255, 36, 48, 128)),
                    new ColorStop(0.8, Color.FromArgb(255, 92, 42, 146)),
                    new ColorStop(1.0, Color.FromArgb(255, 16, 118, 136))),
                new Point(0, 0),
                new Point(1, 1)),
            CornerRadius = 0
        });
        backdrop.Modifiers.Add(new CursorSpotlightModifier {
            Color = Color.FromArgb(72, 110, 224, 255),
            Radius = 360,
            CornerRadius = 0,
            Opacity = 0.75
        });
        root.Children.Add(backdrop);
        layout.GetPlacement(backdrop).SetFill();

        var clock = new ClockElement { Name = "主时钟", Format = "HH:mm" };
        clock.Modifiers.Add(new TypographyModifier {
            FontSize = 96,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidSpec(Color.FromArgb(245, 255, 255, 255))
        });
        clock.Modifiers.Add(new ShadowModifier {
            Color = Color.FromArgb(140, 0, 12, 36),
            BlurRadius = 28,
            OffsetY = 8
        });
        clock.Modifiers.Add(new ParallaxModifier {
            StrengthX = 22,
            StrengthY = 16,
            Smoothness = 0.14
        });
        root.Children.Add(clock);
        var clockPlacement = layout.GetPlacement(clock);
        clockPlacement.HorizontalPin = HorizontalPin.Center;
        clockPlacement.VerticalPin = VerticalPin.Center;
        clockPlacement.OffsetX = 0;
        clockPlacement.OffsetY = -20;

        return new SceneDocument(root);
    }

    static SceneDocument BuildFluidDashboard() {
        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        var layout = (FreeArrangement)root.Arrangement;

        var backdrop = new ContainerElement {
            Name = "渐变背景",
            Overflow = ContainerOverflow.Clip,
            IsLocked = true
        };
        backdrop.Modifiers.Add(new BackgroundModifier {
            Brush = new LinearSpec(
                ImmutableArray.Create(
                    new ColorStop(0.0, Color.FromArgb(255, 28, 42, 112)),
                    new ColorStop(0.55, Color.FromArgb(255, 112, 46, 152)),
                    new ColorStop(1.0, Color.FromArgb(255, 214, 96, 86))),
                new Point(0, 0.2),
                new Point(1, 0.85)),
            CornerRadius = 0
        });
        backdrop.Modifiers.Add(new CursorSpotlightModifier {
            Color = Color.FromArgb(64, 255, 210, 180),
            Radius = 320,
            CornerRadius = 0,
            Opacity = 0.7
        });
        root.Children.Add(backdrop);
        layout.GetPlacement(backdrop).SetFill();

        var clock = new ClockElement { Name = "时间", Format = "HH:mm:ss" };
        clock.Modifiers.Add(new BackgroundModifier {
            Brush = new AcrylicSpec(Color.FromArgb(255, 20, 24, 38), 0.55, 0.45, Color.FromArgb(170, 20, 24, 38)),
            CornerRadius = 16
        });
        clock.Modifiers.Add(new PaddingModifier { Left = 28, Top = 14, Right = 28, Bottom = 14 });
        clock.Modifiers.Add(new CursorSpotlightModifier { Color = Color.FromArgb(90, 255, 255, 255), Radius = 200, CornerRadius = 16 });
        clock.Modifiers.Add(new TypographyModifier {
            FontSize = 54,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidSpec(Colors.White)
        });
        clock.Modifiers.Add(new ParallaxModifier { StrengthX = 16, StrengthY = 12 });
        root.Children.Add(clock);
        var clockPos = layout.GetPlacement(clock);
        clockPos.Left = 96;
        clockPos.Top = 88;

        var stats = new SystemStatsElement { Name = "系统状态" };
        stats.Modifiers.Add(new BackgroundModifier {
            Brush = new AcrylicSpec(Color.FromArgb(255, 20, 24, 38), 0.55, 0.45, Color.FromArgb(170, 20, 24, 38)),
            CornerRadius = 16
        });
        stats.Modifiers.Add(new PaddingModifier { Left = 20, Top = 16, Right = 20, Bottom = 16 });
        stats.Modifiers.Add(new CursorSpotlightModifier { Color = Color.FromArgb(80, 120, 220, 255), Radius = 180, CornerRadius = 16 });
        stats.Modifiers.Add(new TypographyModifier { Foreground = new SolidSpec(Colors.White) });
        stats.Modifiers.Add(new ParallaxModifier { StrengthX = 16, StrengthY = 12 });
        root.Children.Add(stats);
        var statsPos = layout.GetPlacement(stats);
        statsPos.Left = 96;
        statsPos.Top = 228;
        statsPos.Width = 272;

        var note = new NoteElement {
            Name = "桌面便签",
            Title = "今日备忘",
            Text = "在主页点击「编辑桌面」即可自由调整布局、颜色、动效，或更换视频、GIF 与幻灯片壁纸。"
        };
        note.Modifiers.Add(new BackgroundModifier {
            Brush = new AcrylicSpec(Color.FromArgb(255, 24, 24, 36), 0.55, 0.45, Color.FromArgb(170, 24, 24, 36)),
            CornerRadius = 16
        });
        note.Modifiers.Add(new PaddingModifier { Left = 20, Top = 16, Right = 20, Bottom = 16 });
        note.Modifiers.Add(new FloatModifier { AmplitudeY = 6, PeriodSeconds = 5 });
        note.Modifiers.Add(new TypographyModifier { Foreground = new SolidSpec(Colors.White) });
        root.Children.Add(note);
        var notePos = layout.GetPlacement(note);
        notePos.Left = 96;
        notePos.Top = 432;
        notePos.Width = 272;

        return new SceneDocument(root);
    }
}
