using System.Text.Json;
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

public sealed partial class ParallaxModifier : Modifier {
    internal const double MaxStrength = 200;
    internal const double MinSmoothness = 0.05;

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
            .State(write: static (model, data) => {
                data["strengthX"] = Validate(model.StrengthX, "strengthX", -MaxStrength, MaxStrength);
                data["strengthY"] = Validate(model.StrengthY, "strengthY", -MaxStrength, MaxStrength);
                data["smoothness"] = Validate(model.Smoothness, "smoothness", MinSmoothness, 1);
                data["invert"] = model.Invert;
            }, read: static (model, data) => {
                var sx = Validate(CorePlugin.Required<double>(data, "strengthX"), "strengthX", -MaxStrength, MaxStrength);
                var sy = Validate(CorePlugin.Required<double>(data, "strengthY"), "strengthY", -MaxStrength, MaxStrength);
                var smooth = Validate(CorePlugin.Required<double>(data, "smoothness"), "smoothness", MinSmoothness, 1);
                var invert = CorePlugin.Required<bool>(data, "invert");
                model.StrengthX = sx;
                model.StrengthY = sy;
                model.Smoothness = smooth;
                model.Invert = invert;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class ParallaxRuntime : Decorator, IModifierRuntime<ParallaxModifier> {
    readonly TranslateTransform _transform = new();
    ParallaxModifier? _model;
    ModifierContext? _context;
    double _targetX, _targetY;
    double _currentX, _currentY;
    bool _ticking;

    public Decorator Mount(ParallaxModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        RenderTransform = _transform;
        context.PointerChanged += OnPointerChanged;
        UpdateTarget();
        return this;
    }

    public void Update(ParallaxModifier model) => UpdateTarget();

    void OnPointerChanged() => UpdateTarget();

    void UpdateTarget() {
        if (_model is not { } model || _context is not { } context)
            return;
        if (context.NormalizedPointer is { } pointer) {
            var sign = model.Invert ? -1 : 1;
            _targetX = (pointer.X - 0.5) * 2 * model.StrengthX * sign;
            _targetY = (pointer.Y - 0.5) * 2 * model.StrengthY * sign;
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
        var factor = 1 - Math.Pow(1 - Math.Clamp(model.Smoothness, ParallaxModifier.MinSmoothness, 1), delta.TotalSeconds * 60);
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
        _context = null;
        _model = null;
        RenderTransform = null;
    }
}

internal sealed class ParallaxInspector : AppearanceInspector<ParallaxModifier> {
    readonly FANumberBox _strengthX, _strengthY, _smoothness;
    readonly CheckBox _invert = new() { Content = "反向跟随" };

    public ParallaxInspector() {
        _strengthX = Number("水平幅度（DIP）", static (m, v) => m.StrengthX = v, ParallaxModifier.MaxStrength, -ParallaxModifier.MaxStrength);
        _strengthY = Number("垂直幅度（DIP）", static (m, v) => m.StrengthY = v, ParallaxModifier.MaxStrength, -ParallaxModifier.MaxStrength);
        _smoothness = Number("跟随响应（%）", static (m, v) => m.Smoothness = v / 100, 100, ParallaxModifier.MinSmoothness * 100);
        _invert.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Invert = _invert.IsChecked == true;
        };
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10, RowSpacing = 8,
                    Children = { _strengthX, _strengthY, _smoothness }
                },
                _invert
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
