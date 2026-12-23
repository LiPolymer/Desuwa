using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Avalonia.Controls;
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

public sealed partial class ParallaxModifier : Modifier {
    internal const double MaxStrength = 200;
    internal const double MinSmoothness = 0.05;

    internal static readonly ModelField<double> StrengthXField = new("strengthX", "水平幅度", 24, -MaxStrength, MaxStrength,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("strengthX", "水平幅度", -MaxStrength, MaxStrength, "DIP",
            minAmount: -MaxStrength, maxAmount: MaxStrength, defaultAmount: 24, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> StrengthYField = new("strengthY", "垂直幅度", 24, -MaxStrength, MaxStrength,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("strengthY", "垂直幅度", -MaxStrength, MaxStrength, "DIP",
            minAmount: -MaxStrength, maxAmount: MaxStrength, defaultAmount: 24, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> SmoothnessField = new("smoothness", "跟随响应", 0.15, MinSmoothness, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("smoothness", "跟随响应", MinSmoothness, 1, "%", displayScale: 100,
            minAmount: -95, maxAmount: 95, defaultAmount: 0.15, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<bool> InvertField = new("invert", "反向跟随", false,
        Drivable: true, ShowInInspector: false, Slot: DriverSlot.Bool("invert", "反向跟随"));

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
            .Inspector<ParallaxInspector>("鼠标视差")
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

internal sealed class ParallaxInspector : AppearanceInspector<ParallaxModifier> {
    readonly ScrubNumber _strengthX, _strengthY, _smoothness;
    readonly CheckBox _invert = new() { Content = "反向跟随" };

    public ParallaxInspector() {
        _strengthX = Number("水平幅度（DIP）", static (m, v) => m.StrengthX = v, ParallaxModifier.MaxStrength, -ParallaxModifier.MaxStrength);
        _strengthY = Number("垂直幅度（DIP）", static (m, v) => m.StrengthY = v, ParallaxModifier.MaxStrength, -ParallaxModifier.MaxStrength);
        _smoothness = ScrubField("跟随响应（%）", ParallaxModifier.MinSmoothness * 100, 100, static (m, v) => m.Smoothness = v / 100);
        _invert.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Invert = _invert.IsChecked == true;
        };
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                InspectorFieldPair.Create(
                    new DriverField(ParallaxModifier.StrengthXField.Id, _strengthX),
                    new DriverField(ParallaxModifier.StrengthYField.Id, _strengthY)),
                new DriverField(ParallaxModifier.SmoothnessField.Id, _smoothness),
                new DriverField(ParallaxModifier.InvertField.Id, _invert)
            }
        };
    }

    protected override void ShowValues(ParallaxModifier target) {
        _strengthX.Value = target.StrengthX;
        _strengthY.Value = target.StrengthY;
        _smoothness.Value = target.Smoothness * 100;
        _invert.IsChecked = target.Invert;
    }
}
