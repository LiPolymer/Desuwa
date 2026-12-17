using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Motion;

public sealed partial class CursorSpotlightModifier : Modifier {
    internal const double MinRadius = 20;
    internal const double MaxRadius = 1200;

    public override PresentationActivity Activity => Opacity > 0 && Color.A > 0
        ? PresentationActivity.Pointer : PresentationActivity.Static;

    [ObservableProperty] public partial Color Color { get; set; } = Color.FromArgb(102, 255, 255, 255);
    [ObservableProperty] public partial double Radius { get; set; } = 220;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;
    [ObservableProperty] public partial double Opacity { get; set; } = 0.7;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<CursorSpotlightModifier>("spotlight")
            .Catalog("鼠标光晕", "动效", static () => new FluentIcon { Icon = FluentGlyph.CircleHintCursor, FontSize = 16 })
            .Runtime<CursorSpotlightRuntime>()
            .Inspector<CursorSpotlightInspector>("鼠标光晕")
            .State(write: static (model, data) => {
                data["color"] = $"#{model.Color.ToUInt32():X8}";
                data["radius"] = Validate(model.Radius, "radius", MinRadius, MaxRadius);
                data["cornerRadius"] = Validate(model.CornerRadius, "cornerRadius", 0, AppearanceModifiers.MaxDip);
                data["opacity"] = Validate(model.Opacity, "opacity", 0, 1);
            }, read: static (model, data) => {
                var color = BrushState.ReadColor(data, "color");
                var radius = Validate(CorePlugin.Required<double>(data, "radius"), "radius", MinRadius, MaxRadius);
                var corner = Validate(CorePlugin.Required<double>(data, "cornerRadius"), "cornerRadius", 0, AppearanceModifiers.MaxDip);
                var opacity = Validate(CorePlugin.Required<double>(data, "opacity"), "opacity", 0, 1);
                model.Color = color;
                model.Radius = radius;
                model.CornerRadius = corner;
                model.Opacity = opacity;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class CursorSpotlightRuntime : Decorator, IModifierRuntime<CursorSpotlightModifier> {
    readonly SpotlightOverlay _overlay = new();
    CursorSpotlightModifier? _model;
    ModifierContext? _context;
    Point? _localPointer;
    double _fade;
    double _targetFade;
    bool _ticking;

    public Decorator Mount(CursorSpotlightModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        VisualChildren.Add(_overlay);
        context.PointerChanged += OnPointerChanged;
        return this;
    }

    public void Update(CursorSpotlightModifier model) {
        _overlay.Configure(model.Color, model.Radius, model.CornerRadius, model.Opacity);
        OnPointerChanged();
    }

    protected override Size MeasureOverride(Size availableSize) {
        _overlay.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        _overlay.Arrange(new Rect(arranged));
        return arranged;
    }

    void OnPointerChanged() {
        if (_context?.PointerPosition is { } surfacePoint &&
            this.FindAncestorOfType<SceneSurface>() is { } surface &&
            surface.TranslatePoint(surfacePoint, _overlay) is { } local) {
            _localPointer = local;
            _targetFade = 1;
        } else {
            _targetFade = 0;
        }
        EnsureTicking();
    }

    void EnsureTicking() {
        if (_context == null || _ticking)
            return;
        if (Math.Abs(_targetFade - _fade) < 0.01) {
            ApplyFrame(_targetFade);
            return;
        }
        _ticking = true;
        _context.FrameTick += OnFrameTick;
    }

    void StopTicking() {
        if (!_ticking || _context == null)
            return;
        _ticking = false;
        _context.FrameTick -= OnFrameTick;
    }

    void OnFrameTick(TimeSpan delta) {
        var step = delta.TotalSeconds * 8;
        var next = _targetFade > _fade
            ? Math.Min(_targetFade, _fade + step)
            : Math.Max(_targetFade, _fade - step);
        ApplyFrame(next);
        if (Math.Abs(_targetFade - next) < 0.01) {
            ApplyFrame(_targetFade);
            StopTicking();
        }
    }

    void ApplyFrame(double fade) {
        _fade = fade;
        _overlay.UpdateState(_localPointer, fade);
    }

    public void Unmount() {
        StopTicking();
        if (_context != null)
            _context.PointerChanged -= OnPointerChanged;
        VisualChildren.Remove(_overlay);
        _context = null;
        _model = null;
    }

    sealed class SpotlightOverlay : Control {
        readonly RadialGradientBrush _brush = new() {
            GradientStops = {
                new GradientStop(Colors.White, 0),
                new GradientStop(Colors.Transparent, 1)
            }
        };
        double _radius = 220;
        double _cornerRadius = 12;
        double _opacity = 0.7;
        Point? _center;
        double _fade;

        public SpotlightOverlay() {
            IsHitTestVisible = false;
            ZIndex = int.MaxValue;
        }

        public void Configure(Color color, double radius, double cornerRadius, double opacity) {
            _brush.GradientStops[0].Color = color;
            _brush.GradientStops[1].Color = Color.FromArgb(0, color.R, color.G, color.B);
            _radius = radius;
            _cornerRadius = cornerRadius;
            _opacity = opacity;
            InvalidateVisual();
        }

        public void UpdateState(Point? center, double fade) {
            _center = center;
            _fade = fade;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            if (_center is not { } point || _fade <= 0 || _opacity <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
                return;

            var bounds = new Rect(Bounds.Size);
            var rx = _radius / bounds.Width;
            var ry = _radius / bounds.Height;
            var rel = new RelativePoint(point.X / bounds.Width, point.Y / bounds.Height, RelativeUnit.Relative);
            _brush.Center = rel;
            _brush.GradientOrigin = rel;
            _brush.RadiusX = new RelativeScalar(rx, RelativeUnit.Relative);
            _brush.RadiusY = new RelativeScalar(ry, RelativeUnit.Relative);

            using var clip = _cornerRadius > 0
                ? context.PushClip(new RoundedRect(bounds, _cornerRadius))
                : context.PushClip(bounds);
            using var opacity = context.PushOpacity(_opacity * _fade);
            context.DrawRectangle(_brush, null, bounds);
        }
    }
}

internal sealed class CursorSpotlightInspector : AppearanceInspector<CursorSpotlightModifier> {
    readonly ColorPicker _color = new() {
        IsAlphaEnabled = true, IsAlphaVisible = true, IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly FANumberBox _radius, _cornerRadius, _opacity;

    public CursorSpotlightInspector() {
        AutomationProperties.SetName(_color, "光晕颜色");
        _color.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };
        _radius = Number("光晕半径（DIP）", static (m, v) => m.Radius = v, CursorSpotlightModifier.MaxRadius, CursorSpotlightModifier.MinRadius);
        _cornerRadius = Number("裁切圆角（DIP）", static (m, v) => m.CornerRadius = v);
        _opacity = Number("不透明度（%）", static (m, v) => m.Opacity = v / 100, 100);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                InspectorFieldPair.Create(_color, _radius, firstLabel: "光晕颜色"),
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { _cornerRadius, _opacity }
                }
            }
        };
    }

    protected override void ShowValues(CursorSpotlightModifier target) {
        _color.Color = target.Color;
        _radius.Value = target.Radius;
        _cornerRadius.Value = target.CornerRadius;
        _opacity.Value = target.Opacity * 100;
    }
}
