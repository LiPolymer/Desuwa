using Desuwa.Framework.Driving;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Motion;

public sealed partial class ParallaxModifier : Modifier {
    internal const double MaxStrength = 200;
    internal const double MinSmoothness = 0.05;

    static readonly PropertyType<double> StrengthType =
        Properties.Number.WithRange(-MaxStrength, MaxStrength).WithStep(2, largeStep: 10, dragStep: 0.5).WithUnit("DIP").WithFormat("0.#");

    internal static readonly ModelField<double> StrengthXField = new("strengthX", "水平幅度",
        StrengthType, 24.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("strengthX", "水平幅度", -MaxStrength, MaxStrength, "DIP",
            minAmount: -MaxStrength, maxAmount: MaxStrength, defaultAmount: 24, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> StrengthYField = new("strengthY", "垂直幅度",
        StrengthType, 24.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("strengthY", "垂直幅度", -MaxStrength, MaxStrength, "DIP",
            minAmount: -MaxStrength, maxAmount: MaxStrength, defaultAmount: 24, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> SmoothnessField = new("smoothness", "跟随响应",
        Properties.Ratio.WithRange(MinSmoothness, 1), 0.15, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("smoothness", "跟随响应", MinSmoothness, 1, "%", displayScale: 100,
            minAmount: -95, maxAmount: 95, defaultAmount: 0.15, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<bool> InvertField = new("invert", "反向跟随",
        Properties.Boolean, false, drivable: true, showInInspector: false,
        slot: DriverSlot.Bool("invert", "反向跟随"));

    public override PresentationActivity Activity => StrengthX != 0 || StrengthY != 0
        ? PresentationActivity.Pointer : PresentationActivity.Static;

    [ObservableProperty] public partial double StrengthX { get; set; } = 24;
    [ObservableProperty] public partial double StrengthY { get; set; } = 24;
    [ObservableProperty] public partial double Smoothness { get; set; } = 0.15;
    [ObservableProperty] public partial bool Invert { get; set; }

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ParallaxModifier>("parallax")
            .Catalog("鼠标视差", "动效", static () => new FluentIcon { Icon = FluentGlyph.LayerDiagonal, FontSize = 16 })
            .Runtime<ParallaxRuntime>()
            .Inspector("鼠标视差", static ui => {
                ui.Row(static row => {
                    row.Field(StrengthXField, "水平幅度（DIP）");
                    row.Field(StrengthYField, "垂直幅度（DIP）");
                });
                ui.Field(SmoothnessField, "跟随响应（%）");
                ui.Field(InvertField);
            })
            .Field(StrengthXField, static model => model.StrengthX, static (model, value) => model.StrengthX = value)
            .Field(StrengthYField, static model => model.StrengthY, static (model, value) => model.StrengthY = value)
            .Field(SmoothnessField, static model => model.Smoothness, static (model, value) => model.Smoothness = value)
            .Field(InvertField, static model => model.Invert, static (model, value) => model.Invert = value);
    }
}

internal sealed class ParallaxRuntime : Decorator, IModifierRuntime<ParallaxModifier> {
    readonly TranslateTransform _transform = new();
    ParallaxModifier? _model;
    ModifierContext? _context;
    IDriverValues? _drivers;
    double _targetX, _targetY;
    double _currentX, _currentY;
    bool _ticking;

    public Decorator Mount(ParallaxModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        RenderTransform = _transform;
        context.PointerChanged += OnPointerChanged;
        _drivers = context.BindDrivers(_ => UpdateTarget());
        return this;
    }

    public void Update(ParallaxModifier model) {
        _model = model;
        UpdateTarget();
    }

    void OnPointerChanged() => UpdateTarget();

    void UpdateTarget() {
        if (_model is not { } model || _context is not { } context)
            return;
        if (context.NormalizedPointer is { } pointer) {
            var invert = _drivers?.Get(ParallaxModifier.InvertField, model.Invert) ?? model.Invert;
            var strengthX = _drivers?.Get(ParallaxModifier.StrengthXField, model.StrengthX) ?? model.StrengthX;
            var strengthY = _drivers?.Get(ParallaxModifier.StrengthYField, model.StrengthY) ?? model.StrengthY;
            var sign = invert ? -1 : 1;
            _targetX = (pointer.X - 0.5) * 2 * strengthX * sign;
            _targetY = (pointer.Y - 0.5) * 2 * strengthY * sign;
        } else {
            _targetX = 0;
            _targetY = 0;
        }
        EnsureTicking();
    }

    void EnsureTicking() {
        if (_context == null || _ticking)
            return;
        if (Math.Abs(_targetX - _currentX) < 0.05 && Math.Abs(_targetY - _currentY) < 0.05) {
            SetOffset(_targetX, _targetY);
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
        if (_model is not { } model) {
            StopTicking();
            return;
        }
        var smoothness = _drivers?.Get(ParallaxModifier.SmoothnessField, model.Smoothness) ?? model.Smoothness;
        var factor = 1 - Math.Pow(1 - Math.Clamp(smoothness, ParallaxModifier.MinSmoothness, 1), delta.TotalSeconds * 60);
        var nextX = _currentX + (_targetX - _currentX) * factor;
        var nextY = _currentY + (_targetY - _currentY) * factor;
        if (Math.Abs(_targetX - nextX) < 0.05 && Math.Abs(_targetY - nextY) < 0.05) {
            SetOffset(_targetX, _targetY);
            StopTicking();
            return;
        }
        SetOffset(nextX, nextY);
    }

    void SetOffset(double x, double y) {
        _currentX = x;
        _currentY = y;
        _transform.X = x;
        _transform.Y = y;
    }

    public void Unmount() {
        StopTicking();
        if (_context != null)
            _context.PointerChanged -= OnPointerChanged;
        _drivers = null;
        _context = null;
        _model = null;
        RenderTransform = null;
    }
}
