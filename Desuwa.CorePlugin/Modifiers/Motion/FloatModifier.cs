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

public sealed partial class FloatModifier : Modifier {
    internal const double MaxAmplitude = 200;
    internal const double MinPeriod = 0.2;
    internal const double MaxPeriod = 60;

    internal static readonly ModelField<double> AmplitudeXField = new("amplitudeX", "水平幅度", 0, 0, MaxAmplitude,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("amplitudeX", "水平幅度", 0, MaxAmplitude, "DIP",
            minAmount: -MaxAmplitude, maxAmount: MaxAmplitude, defaultAmount: 12, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> AmplitudeYField = new("amplitudeY", "垂直幅度", 8, 0, MaxAmplitude,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("amplitudeY", "垂直幅度", 0, MaxAmplitude, "DIP",
            minAmount: -MaxAmplitude, maxAmount: MaxAmplitude, defaultAmount: 12, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> PeriodSecondsField = new("periodSeconds", "周期", 4, MinPeriod, MaxPeriod,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("periodSeconds", "周期", MinPeriod, MaxPeriod, "秒",
            minAmount: -30, maxAmount: 30, defaultAmount: 1, smallChange: 0.1, largeChange: 1, dragStep: 0.05, format: "0.##"));
    internal static readonly ModelField<double> PhaseOffsetField = new("phaseOffset", "相位偏移", 0, 0, 360,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("phaseOffset", "相位偏移", 0, 360, "°", clamp: false,
            minAmount: -360, maxAmount: 360, defaultAmount: 45, smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#"));

    public override PresentationActivity Activity => AmplitudeX > 0 || AmplitudeY > 0
        ? PresentationActivity.Animated : PresentationActivity.Static;

    [ObservableProperty] public partial double AmplitudeX { get; set; }
    [ObservableProperty] public partial double AmplitudeY { get; set; } = 8;
    [ObservableProperty] public partial double PeriodSeconds { get; set; } = 4;
    [ObservableProperty] public partial double PhaseOffset { get; set; }

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<FloatModifier>("float")
            .Catalog("呼吸漂浮", "动效", static () => new FluentIcon { Icon = FluentGlyph.ArrowMove, FontSize = 16 })
            .Runtime<FloatRuntime>()
            .Inspector<FloatInspector>("呼吸漂浮")
            .Field(AmplitudeXField, static model => model.AmplitudeX, static (model, value) => model.AmplitudeX = value)
            .Field(AmplitudeYField, static model => model.AmplitudeY, static (model, value) => model.AmplitudeY = value)
            .Field(PeriodSecondsField, static model => model.PeriodSeconds, static (model, value) => model.PeriodSeconds = value)
            .Field(PhaseOffsetField, static model => model.PhaseOffset, static (model, value) => model.PhaseOffset = value);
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
        var ax = _drivers?.Get(FloatModifier.AmplitudeXField, model.AmplitudeX) ?? model.AmplitudeX;
        var ay = _drivers?.Get(FloatModifier.AmplitudeYField, model.AmplitudeY) ?? model.AmplitudeY;
        var period = _drivers?.Get(FloatModifier.PeriodSecondsField, model.PeriodSeconds) ?? model.PeriodSeconds;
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
        var ax = _drivers?.Get(FloatModifier.AmplitudeXField, model.AmplitudeX) ?? model.AmplitudeX;
        var ay = _drivers?.Get(FloatModifier.AmplitudeYField, model.AmplitudeY) ?? model.AmplitudeY;
        var phaseOffset = _drivers?.Get(FloatModifier.PhaseOffsetField, model.PhaseOffset) ?? model.PhaseOffset;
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

internal sealed class FloatInspector : AppearanceInspector<FloatModifier> {
    readonly ScrubNumber _ampX, _ampY, _period, _phase;

    public FloatInspector() {
        _ampX = Number("水平幅度（DIP）", static (m, v) => m.AmplitudeX = v, FloatModifier.MaxAmplitude);
        _ampY = Number("垂直幅度（DIP）", static (m, v) => m.AmplitudeY = v, FloatModifier.MaxAmplitude);
        _period = Number("周期（秒）", static (m, v) => m.PeriodSeconds = v, FloatModifier.MaxPeriod, FloatModifier.MinPeriod);
        _period.SmallChange = 0.1;
        _period.LargeChange = 1;
        _phase = ScrubField("相位偏移（°）", 0, 360, static (m, v) => m.PhaseOffset = v);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                InspectorFieldPair.Create(
                    new DriverField(FloatModifier.AmplitudeXField.Id, _ampX),
                    new DriverField(FloatModifier.AmplitudeYField.Id, _ampY)),
                InspectorFieldPair.Create(
                    new DriverField(FloatModifier.PeriodSecondsField.Id, _period),
                    new DriverField(FloatModifier.PhaseOffsetField.Id, _phase))
            }
        };
    }

    protected override void ShowValues(FloatModifier target) {
        _ampX.Value = target.AmplitudeX;
        _ampY.Value = target.AmplitudeY;
        _period.Value = target.PeriodSeconds;
        _phase.Value = target.PhaseOffset;
    }
}
