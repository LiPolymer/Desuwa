using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Motion;

public sealed partial class CursorSpotlightModifier : Modifier {
    internal const double MinRadius = 20;
    internal const double MaxRadius = 1200;

    internal static readonly ModelField<Color> ColorField = new("color", "光晕颜色", Color.FromArgb(102, 255, 255, 255),
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Color("color", "光晕颜色"));
    internal static readonly ModelField<double> RadiusField = new("radius", "光晕半径", 220, MinRadius, MaxRadius,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("radius", "光晕半径", MinRadius, MaxRadius, "DIP",
            minAmount: -600, maxAmount: 600, defaultAmount: 60, smallChange: 10, largeChange: 40, dragStep: 1, format: "0.#"));
    internal static readonly ModelField<double> CornerRadiusField = new("cornerRadius", "裁切圆角", 12, 0, AppearanceModifiers.MaxDip,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("cornerRadius", "裁切圆角", 0, AppearanceModifiers.MaxDip, "DIP",
            minAmount: -256, maxAmount: 256, defaultAmount: 12, smallChange: 2, largeChange: 8, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> OpacityField = new("opacity", "不透明度", 0.7, 0, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("opacity", "不透明度", 0, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: -0.3, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));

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
            .Field(ColorField, static model => model.Color, static (model, value) => model.Color = value)
            .Field(RadiusField, static model => model.Radius, static (model, value) => model.Radius = value)
            .Field(CornerRadiusField, static model => model.CornerRadius, static (model, value) => model.CornerRadius = value)
            .Field(OpacityField, static model => model.Opacity, static (model, value) => model.Opacity = value);
    }
}

internal sealed class CursorSpotlightRuntime : Decorator, IModifierRuntime<CursorSpotlightModifier> {
    readonly SpotlightOverlay _overlay = new();
    CursorSpotlightModifier? _model;
    ModifierContext? _context;
    IDriverValues? _drivers;
    Point? _localPointer;
    double _fade;
    double _targetFade;
    bool _ticking;

    public Decorator Mount(CursorSpotlightModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        VisualChildren.Add(_overlay);
        context.PointerChanged += OnPointerChanged;
        _drivers = context.BindDrivers(_ => ApplyConfig());
        return this;
    }

    public void Update(CursorSpotlightModifier model) {
        _model = model;
        ApplyConfig();
        OnPointerChanged();
    }

    void ApplyConfig() {
        if (_model is not { } model)
            return;
        _overlay.Configure(
            _drivers?.Get(CursorSpotlightModifier.ColorField, model.Color) ?? model.Color,
            _drivers?.Get(CursorSpotlightModifier.RadiusField, model.Radius) ?? model.Radius,
            _drivers?.Get(CursorSpotlightModifier.CornerRadiusField, model.CornerRadius) ?? model.CornerRadius,
            _drivers?.Get(CursorSpotlightModifier.OpacityField, model.Opacity) ?? model.Opacity);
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
        if (_context?.PointerPositionIn(_overlay) is { } local) {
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
        _drivers = null;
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
    readonly ScrubNumber _radius, _cornerRadius, _opacity;

    public CursorSpotlightInspector() {
        AutomationProperties.SetName(_color, "光晕颜色");
        _color.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };
        _radius = Number("光晕半径（DIP）", static (m, v) => m.Radius = v, CursorSpotlightModifier.MaxRadius, CursorSpotlightModifier.MinRadius);
        _cornerRadius = Number("裁切圆角（DIP）", static (m, v) => m.CornerRadius = v);
        _opacity = ScrubField("不透明度（%）", 0, 100, static (m, v) => m.Opacity = v / 100);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                InspectorFieldPair.Create(
                    new DriverField(CursorSpotlightModifier.ColorField.Id, _color),
                    new DriverField(CursorSpotlightModifier.RadiusField.Id, _radius),
                    firstLabel: "光晕颜色"),
                InspectorFieldPair.Create(
                    new DriverField(CursorSpotlightModifier.CornerRadiusField.Id, _cornerRadius),
                    new DriverField(CursorSpotlightModifier.OpacityField.Id, _opacity))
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
