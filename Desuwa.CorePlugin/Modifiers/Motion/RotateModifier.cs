using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Motion;

public sealed partial class RotateModifier : Modifier {
    internal const double MaxAngle = 360;
    internal const double MaxSpeed = 360;

    public override PresentationActivity Activity => SpeedDegPerSec != 0
        ? PresentationActivity.Animated : PresentationActivity.Static;

    [ObservableProperty] public partial double Angle { get; set; }
    [ObservableProperty] public partial double SpeedDegPerSec { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<RotateModifier>("rotate")
            .Catalog("旋转", "动效", static () => new FluentIcon { Icon = FluentGlyph.ArrowRotateClockwise, FontSize = 16 })
            .Runtime<RotateRuntime>()
            .Inspector<RotateInspector>("旋转")
            .State(write: static (model, data) => {
                data["angle"] = Validate(model.Angle, "angle", -MaxAngle, MaxAngle);
                data["speedDegPerSec"] = Validate(model.SpeedDegPerSec, "speedDegPerSec", -MaxSpeed, MaxSpeed);
            }, read: static (model, data) => {
                var angle = Validate(CorePlugin.Required<double>(data, "angle"), "angle", -MaxAngle, MaxAngle);
                var speed = Validate(CorePlugin.Required<double>(data, "speedDegPerSec"), "speedDegPerSec", -MaxSpeed, MaxSpeed);
                model.Angle = angle;
                model.SpeedDegPerSec = speed;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class RotateRuntime : Decorator, IModifierRuntime<RotateModifier> {
    readonly RotateTransform _transform = new();
    RotateModifier? _model;
    ModifierContext? _context;
    MotionPhases.Phase _phase = null!;
    bool _ticking;

    public Decorator Mount(RotateModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        _phase = MotionPhases.For(model, context);
        RenderTransformOrigin = RelativePoint.Center;
        RenderTransform = _transform;
        return this;
    }

    public void Update(RotateModifier model) {
        bool shouldTick = (model.Activity & PresentationActivity.Animated) != 0;
        _phase.SetRate(model.SpeedDegPerSec / 360);
        if (shouldTick && !_ticking && _context != null) {
            _ticking = true;
            _context.FrameTick += OnFrameTick;
        } else if (!shouldTick && _ticking && _context != null) {
            _ticking = false;
            _context.FrameTick -= OnFrameTick;
        }
        Apply(model);
    }

    void OnFrameTick(TimeSpan delta) {
        if (_model is { } model)
            Apply(model);
    }

    void Apply(RotateModifier model) => _transform.Angle = model.Angle + _phase.Cycles * 360;

    public void Unmount() {
        if (_ticking && _context != null)
            _context.FrameTick -= OnFrameTick;
        _ticking = false;
        _context = null;
        _model = null;
        RenderTransform = null;
    }
}

internal sealed class RotateInspector : AppearanceInspector<RotateModifier> {
    readonly FANumberBox _angle, _speed;

    public RotateInspector() {
        _angle = Number("初始角度（°）", static (m, v) => m.Angle = v, RotateModifier.MaxAngle, -RotateModifier.MaxAngle);
        _speed = Number("旋转速度（°/秒）", static (m, v) => m.SpeedDegPerSec = v, RotateModifier.MaxSpeed, -RotateModifier.MaxSpeed);
        Content = new StackPanel {
            Spacing = 6,
            Children = {
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _angle, _speed } },
                new TextBlock { Text = "设为 0 表示静态角度。", FontSize = 12, Opacity = 0.75 }
            }
        };
    }

    protected override void ShowValues(RotateModifier target) {
        _angle.Value = target.Angle;
        _speed.Value = target.SpeedDegPerSec;
    }
}
