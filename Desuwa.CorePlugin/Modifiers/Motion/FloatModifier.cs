using Desuwa.Framework.Driving;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Motion;

public sealed partial class FloatModifier : Modifier {
    internal const double MaxAmplitude = 200;
    internal const double MinPeriod = 0.2;
    internal const double MaxPeriod = 60;

    static readonly PropertyType<double> AmplitudeType =
        CoreProperties.Dip.WithRange(0, MaxAmplitude).WithStep(1, largeStep: 5, dragStep: 0.25).WithFormat("0.#");
    static readonly PropertyType<double> PeriodType =
        Properties.Duration.WithRange(MinPeriod, MaxPeriod).WithStep(0.1, largeStep: 1, dragStep: 0.05).WithUnit("秒").WithFormat("0.##");
    static readonly PropertyType<double> PhaseType =
        Properties.Angle.WithRange(0, 360, clamp: false).WithStep(5, largeStep: 15, dragStep: 0.5).WithFormat("0.#");

    static readonly DriverSlot AmplitudeXSlot = DriverSlot.Number("amplitudeX", "水平幅度", 0, MaxAmplitude, "DIP",
        minAmount: -MaxAmplitude, maxAmount: MaxAmplitude, defaultAmount: 12, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");
    static readonly DriverSlot AmplitudeYSlot = DriverSlot.Number("amplitudeY", "垂直幅度", 0, MaxAmplitude, "DIP",
        minAmount: -MaxAmplitude, maxAmount: MaxAmplitude, defaultAmount: 12, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");
    static readonly DriverSlot PeriodSecondsSlot = DriverSlot.Number("periodSeconds", "周期", MinPeriod, MaxPeriod, "秒",
        minAmount: -30, maxAmount: 30, defaultAmount: 1, smallChange: 0.1, largeChange: 1, dragStep: 0.05, format: "0.##");
    static readonly DriverSlot PhaseOffsetSlot = DriverSlot.Number("phaseOffset", "相位偏移", 0, 360, "°", clamp: false,
        minAmount: -360, maxAmount: 360, defaultAmount: 45, smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#");

    public override PresentationActivity Activity => AmplitudeX > 0 || AmplitudeY > 0
        ? PresentationActivity.Animated : PresentationActivity.Static;

    [ModelProperty("amplitudeX", "水平幅度", Type = nameof(AmplitudeType), Drivable = true, ShowInInspector = false, Slot = nameof(AmplitudeXSlot))]
    public partial double AmplitudeX { get; set; }
    [ModelProperty("amplitudeY", "垂直幅度", Type = nameof(AmplitudeType), Drivable = true, ShowInInspector = false, Slot = nameof(AmplitudeYSlot))]
    public partial double AmplitudeY { get; set; } = 8;
    [ModelProperty("periodSeconds", "周期", Type = nameof(PeriodType), Drivable = true, ShowInInspector = false, Slot = nameof(PeriodSecondsSlot))]
    public partial double PeriodSeconds { get; set; } = 4;
    [ModelProperty("phaseOffset", "相位偏移", Type = nameof(PhaseType), Drivable = true, ShowInInspector = false, Slot = nameof(PhaseOffsetSlot))]
    public partial double PhaseOffset { get; set; }

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<FloatModifier>("float")
            .Catalog("呼吸漂浮", "动效", static () => new FluentIcon { Icon = FluentGlyph.ArrowMove, FontSize = 16 })
            .Runtime<FloatRuntime>()
            .Inspector("呼吸漂浮", static ui => {
                ui.Row(static row => {
                    row.Field(AmplitudeXField, "水平幅度（DIP）");
                    row.Field(AmplitudeYField, "垂直幅度（DIP）");
                });
                ui.Row(static row => {
                    row.Field(PeriodSecondsField, "周期（秒）");
                    row.Field(PhaseOffsetField, "相位偏移（°）");
                });
            });
    }
}

internal sealed class FloatRuntime : Decorator, IModifierRuntime<FloatModifier> {
    readonly TranslateTransform _transform = new();
    FloatModifier? _model;
    ModifierContext? _context;
    IDriverValues? _drivers;
    MotionPhases.Phase _phase = null!;
    bool _ticking;

    public Decorator Mount(FloatModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        _phase = MotionPhases.For(model, context);
        RenderTransform = _transform;
        _drivers = context.BindDrivers(_ => ApplyState());
        return this;
    }

    public void Update(FloatModifier model) {
        _model = model;
        ApplyState();
    }

    void ApplyState() {
        if (_model is not { } model)
            return;
        var ax = _drivers?.Get(FloatModifier.AmplitudeXField) ?? model.AmplitudeX;
        var ay = _drivers?.Get(FloatModifier.AmplitudeYField) ?? model.AmplitudeY;
        var period = _drivers?.Get(FloatModifier.PeriodSecondsField) ?? model.PeriodSeconds;
        bool shouldTick = ax > 0 || ay > 0;
        _phase.SetRate(1 / Math.Max(FloatModifier.MinPeriod, period));
        if (shouldTick && !_ticking && _context != null) {
            _ticking = true;
            _context.FrameTick += OnFrameTick;
        } else if (!shouldTick && _ticking && _context != null) {
            _ticking = false;
            _context.FrameTick -= OnFrameTick;
        }
        Apply();
    }

    void OnFrameTick(TimeSpan delta) => Apply();

    void Apply() {
        if (_model is not { } model)
            return;
        var ax = _drivers?.Get(FloatModifier.AmplitudeXField) ?? model.AmplitudeX;
        var ay = _drivers?.Get(FloatModifier.AmplitudeYField) ?? model.AmplitudeY;
        var phaseOffset = _drivers?.Get(FloatModifier.PhaseOffsetField) ?? model.PhaseOffset;
        var angle = _phase.Cycles * Math.Tau + phaseOffset * Math.PI / 180.0;
        _transform.X = Math.Sin(angle) * ax;
        _transform.Y = Math.Cos(angle) * ay;
    }

    public void Unmount() {
        if (_ticking && _context != null)
            _context.FrameTick -= OnFrameTick;
        _ticking = false;
        _drivers = null;
        _context = null;
        _model = null;
        RenderTransform = null;
    }
}
