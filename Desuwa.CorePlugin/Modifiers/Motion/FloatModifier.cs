using Desuwa.Framework.Editing;
using System.Text.Json;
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
            .State(write: static (model, data) => {
                data["amplitudeX"] = Validate(model.AmplitudeX, "amplitudeX", 0, MaxAmplitude);
                data["amplitudeY"] = Validate(model.AmplitudeY, "amplitudeY", 0, MaxAmplitude);
                data["periodSeconds"] = Validate(model.PeriodSeconds, "periodSeconds", MinPeriod, MaxPeriod);
                data["phaseOffset"] = Validate(model.PhaseOffset, "phaseOffset", 0, 360);
            }, read: static (model, data) => {
                var ax = Validate(CorePlugin.Required<double>(data, "amplitudeX"), "amplitudeX", 0, MaxAmplitude);
                var ay = Validate(CorePlugin.Required<double>(data, "amplitudeY"), "amplitudeY", 0, MaxAmplitude);
                var period = Validate(CorePlugin.Required<double>(data, "periodSeconds"), "periodSeconds", MinPeriod, MaxPeriod);
                var phase = Validate(CorePlugin.Required<double>(data, "phaseOffset"), "phaseOffset", 0, 360);
                model.AmplitudeX = ax;
                model.AmplitudeY = ay;
                model.PeriodSeconds = period;
                model.PhaseOffset = phase;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class FloatRuntime : Decorator, IModifierRuntime<FloatModifier> {
    readonly TranslateTransform _transform = new();
    FloatModifier? _model;
    ModifierContext? _context;
    MotionPhases.Phase _phase = null!;
    bool _ticking;

    public Decorator Mount(FloatModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        _phase = MotionPhases.For(model, context);
        RenderTransform = _transform;
        return this;
    }

    public void Update(FloatModifier model) {
        bool shouldTick = (model.Activity & PresentationActivity.Animated) != 0;
        _phase.SetRate(1 / Math.Max(FloatModifier.MinPeriod, model.PeriodSeconds));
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
        var angle = _phase.Cycles * Math.Tau + model.PhaseOffset * Math.PI / 180.0;
        _transform.X = Math.Sin(angle) * model.AmplitudeX;
        _transform.Y = Math.Cos(angle) * model.AmplitudeY;
    }

    public void Unmount() {
        if (_ticking && _context != null)
            _context.FrameTick -= OnFrameTick;
        _ticking = false;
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
            Children = { InspectorFieldPair.Create(_ampX, _ampY), InspectorFieldPair.Create(_period, _phase) }
        };
    }

    protected override void ShowValues(FloatModifier target) {
        _ampX.Value = target.AmplitudeX;
        _ampY.Value = target.AmplitudeY;
        _period.Value = target.PeriodSeconds;
        _phase.Value = target.PhaseOffset;
    }
}
