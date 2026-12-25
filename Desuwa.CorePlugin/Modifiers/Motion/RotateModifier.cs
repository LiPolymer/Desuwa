using Desuwa.Framework.Driving;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Motion;

public sealed partial class RotateModifier : Modifier {
    internal const double MaxAngle = 360;
    internal const double MaxSpeed = 360;

    static readonly PropertyType<double> AngleType =
        Properties.Angle.WithRange(-MaxAngle, MaxAngle, clamp: false).WithStep(5, largeStep: 15, dragStep: 0.5).WithFormat("0.#");
    static readonly PropertyType<double> SpeedType =
        Properties.Number.WithRange(-MaxSpeed, MaxSpeed).WithStep(2, largeStep: 10, dragStep: 0.5).WithUnit("°/秒").WithFormat("0.#");

    internal static readonly ModelField<double> AngleField = new("angle", "初始角度",
        AngleType, 0.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("angle", "初始角度", -MaxAngle, MaxAngle, "°", clamp: false,
            minAmount: -MaxAngle, maxAmount: MaxAngle, defaultAmount: 30, smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> SpeedDegPerSecField = new("speedDegPerSec", "旋转速度",
        SpeedType, 12.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("speedDegPerSec", "旋转速度", -MaxSpeed, MaxSpeed, "°/秒",
            minAmount: -MaxSpeed, maxAmount: MaxSpeed, defaultAmount: 30, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));

    public override PresentationActivity Activity => SpeedDegPerSec != 0
        ? PresentationActivity.Animated : PresentationActivity.Static;

    [ObservableProperty] public partial double Angle { get; set; }
    [ObservableProperty] public partial double SpeedDegPerSec { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<RotateModifier>("rotate")
            .Catalog("旋转", "动效", static () => new FluentIcon { Icon = FluentGlyph.ArrowRotateClockwise, FontSize = 16 })
            .Runtime<RotateRuntime>()
            .Inspector("旋转", static ui => {
                ui.Row(static row => {
                    row.Field(AngleField, "初始角度（°）");
                    row.Field(SpeedDegPerSecField, "旋转速度（°/秒）");
                });
                ui.Custom(static (_, _) => new TextBlock { Text = "设为 0 表示静态角度。", FontSize = 12, Opacity = 0.75 });
            })
            .Field(AngleField, static model => model.Angle, static (model, value) => model.Angle = value)
            .Field(SpeedDegPerSecField, static model => model.SpeedDegPerSec, static (model, value) => model.SpeedDegPerSec = value);
    }
}

internal sealed class RotateRuntime : Decorator, IModifierRuntime<RotateModifier> {
    readonly RotateTransform _transform = new();
    RotateModifier? _model;
    ModifierContext? _context;
    IDriverValues? _drivers;
    MotionPhases.Phase _phase = null!;
    bool _ticking;

    public Decorator Mount(RotateModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        _phase = MotionPhases.For(model, context);
        RenderTransformOrigin = RelativePoint.Center;
        RenderTransform = _transform;
        _drivers = context.BindDrivers(_ => ApplyState());
        return this;
    }

    public void Update(RotateModifier model) {
        _model = model;
        ApplyState();
    }

    void ApplyState() {
        if (_model is not { } model)
            return;
        var speed = _drivers?.Get(RotateModifier.SpeedDegPerSecField, model.SpeedDegPerSec) ?? model.SpeedDegPerSec;
        bool shouldTick = speed != 0;
        _phase.SetRate(speed / 360);
        if (shouldTick && !_ticking && _context != null) {
            _ticking = true;
            _context.FrameTick += OnFrameTick;
        } else if (!shouldTick && _ticking && _context != null) {
            _ticking = false;
            _context.FrameTick -= OnFrameTick;
        }
        ApplyAngle(model);
    }

    void OnFrameTick(TimeSpan delta) {
        if (_model is { } model)
            ApplyAngle(model);
    }

    void ApplyAngle(RotateModifier model) {
        var angle = _drivers?.Get(RotateModifier.AngleField, model.Angle) ?? model.Angle;
        _transform.Angle = angle + _phase.Cycles * 360;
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
