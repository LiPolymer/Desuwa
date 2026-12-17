using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Hover;

public sealed partial class HoverTransformModifier : Modifier {
    internal const double DefaultScale = 1.04;
    internal const double MinScale = 0.5;
    internal const double MaxScale = 2.0;

    internal const double DefaultLiftY = -4;
    internal const double MinLiftY = -100;
    internal const double MaxLiftY = 100;

    internal const double DefaultTiltAngle = 6;
    internal const double MinTiltAngle = 0;
    internal const double MaxTiltAngle = 25;

    internal const double DefaultSmoothness = 12;
    internal const double MinSmoothness = 1;
    internal const double MaxSmoothness = 40;

    public override PresentationActivity Activity => Scale != 1 || LiftY != 0 || TiltAngle > 0
        ? PresentationActivity.Pointer : PresentationActivity.Static;

    [ObservableProperty] public partial double Scale { get; set; } = DefaultScale;
    [ObservableProperty] public partial double LiftY { get; set; } = DefaultLiftY;
    [ObservableProperty] public partial double TiltAngle { get; set; } = DefaultTiltAngle;
    [ObservableProperty] public partial double Smoothness { get; set; } = DefaultSmoothness;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<HoverTransformModifier>("hover-transform")
            .Catalog("悬浮微动与 3D 倾角", "交互", static () => new FluentIcon { Icon = FluentGlyph.CubeRotate, FontSize = 16 })
            .SingleInstance()
            .Runtime<HoverTransformRuntime>()
            .Inspector<HoverTransformInspector>("悬浮微动与 3D 倾角")
            .State(write: static (model, data) => {
                data["scale"] = Validate(model.Scale, "scale", MinScale, MaxScale);
                data["liftY"] = Validate(model.LiftY, "liftY", MinLiftY, MaxLiftY);
                data["tiltAngle"] = Validate(model.TiltAngle, "tiltAngle", MinTiltAngle, MaxTiltAngle);
                data["smoothness"] = Validate(model.Smoothness, "smoothness", MinSmoothness, MaxSmoothness);
            }, read: static (model, data) => {
                var scale = Validate(CorePlugin.Required<double>(data, "scale"), "scale", MinScale, MaxScale);
                var liftY = Validate(CorePlugin.Required<double>(data, "liftY"), "liftY", MinLiftY, MaxLiftY);
                var tiltAngle = Validate(CorePlugin.Required<double>(data, "tiltAngle"), "tiltAngle", MinTiltAngle, MaxTiltAngle);
                var smoothness = Validate(CorePlugin.Required<double>(data, "smoothness"), "smoothness", MinSmoothness, MaxSmoothness);
                model.Scale = scale;
                model.LiftY = liftY;
                model.TiltAngle = tiltAngle;
                model.Smoothness = smoothness;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max
            ? value
            : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class HoverTransformRuntime : Border, IModifierRuntime<HoverTransformModifier> {
    const double ScaleEpsilon = 0.0005;
    const double LiftEpsilon = 0.05;
    const double AngleEpsilon = 0.02;

    readonly ScaleTransform _scale = new(1, 1);
    readonly TranslateTransform _translate = new();
    readonly Rotate3DTransform _rotate3D = new() { Depth = 600 };
    readonly TransformGroup _transformGroup = new();

    HoverTransformModifier? _model;
    ModifierContext? _context;
    Point? _directPointer;

    double _currentScale = 1;
    double _currentLiftY;
    double _currentAngleX;
    double _currentAngleY;

    double _targetScale = 1;
    double _targetLiftY;
    double _targetAngleX;
    double _targetAngleY;

    bool _ticking;

    public HoverTransformRuntime() {
        _transformGroup.Children.Add(_scale);
        _transformGroup.Children.Add(_translate);
        _transformGroup.Children.Add(_rotate3D);
    }

    public Decorator Mount(HoverTransformModifier model, ModifierContext context) {
        _model = model;
        _context = context;
        Background = Brushes.Transparent;
        RenderTransformOrigin = RelativePoint.Center;
        RenderTransform = _transformGroup;

        context.PreviewPointerChanged += OnPointerStateChanged;
        context.PointerChanged += OnPointerStateChanged;

        UpdateTargets();
        return this;
    }

    public void Update(HoverTransformModifier model) => UpdateTargets();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == IsPointerOverProperty) {
            if (!IsPointerOver)
                _directPointer = null;
            UpdateTargets();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        _directPointer = e.GetPosition(this);
        UpdateTargets();
    }

    protected override void OnPointerExited(PointerEventArgs e) {
        base.OnPointerExited(e);
        _directPointer = null;
        UpdateTargets();
    }

    void OnPointerStateChanged() => UpdateTargets();

    void UpdateTargets() {
        if (_model is not { } model || _context is not { } context)
            return;

        var isHovered = IsPointerOver || context.IsPreviewPointerOver;
        if (!isHovered) {
            _targetScale = 1;
            _targetLiftY = 0;
            _targetAngleX = 0;
            _targetAngleY = 0;
            EnsureTicking();
            return;
        }

        _targetScale = model.Scale;
        _targetLiftY = model.LiftY;

        if (model.TiltAngle > 0 && Bounds.Width > 0 && Bounds.Height > 0 && TryGetLocalPointer(out var local)) {
            var nx = Math.Clamp((local.X / Bounds.Width - 0.5) * 2, -1, 1);
            var ny = Math.Clamp((local.Y / Bounds.Height - 0.5) * 2, -1, 1);
            _targetAngleX = -ny * model.TiltAngle;
            _targetAngleY = nx * model.TiltAngle;
        } else {
            _targetAngleX = 0;
            _targetAngleY = 0;
        }

        EnsureTicking();
    }

    bool TryGetLocalPointer(out Point local) {
        if (_directPointer is { } direct) {
            local = direct;
            return true;
        }
        if (_context?.PointerPosition is { } surfacePoint &&
            this.FindAncestorOfType<SceneSurface>() is { } surface &&
            surface.TranslatePoint(surfacePoint, this) is { } translated) {
            local = translated;
            return true;
        }
        local = default;
        return false;
    }

    void EnsureTicking() {
        if (_context is null || _ticking)
            return;
        if (IsConverged(_currentScale, _currentLiftY, _currentAngleX, _currentAngleY)) {
            ApplyState(_targetScale, _targetLiftY, _targetAngleX, _targetAngleY);
            return;
        }
        _ticking = true;
        _context.FrameTick += OnFrameTick;
    }

    void StopTicking() {
        if (!_ticking || _context is null)
            return;
        _ticking = false;
        _context.FrameTick -= OnFrameTick;
    }

    void OnFrameTick(TimeSpan delta) {
        if (_model is not { } model) {
            StopTicking();
            return;
        }

        var dt = Math.Clamp(delta.TotalSeconds, 0, 0.1);
        var rate = Math.Clamp(model.Smoothness, HoverTransformModifier.MinSmoothness, HoverTransformModifier.MaxSmoothness);
        var factor = 1 - Math.Exp(-rate * dt);

        var nextScale = _currentScale + (_targetScale - _currentScale) * factor;
        var nextLiftY = _currentLiftY + (_targetLiftY - _currentLiftY) * factor;
        var nextAngleX = _currentAngleX + (_targetAngleX - _currentAngleX) * factor;
        var nextAngleY = _currentAngleY + (_targetAngleY - _currentAngleY) * factor;

        if (IsConverged(nextScale, nextLiftY, nextAngleX, nextAngleY)) {
            ApplyState(_targetScale, _targetLiftY, _targetAngleX, _targetAngleY);
            StopTicking();
            return;
        }

        ApplyState(nextScale, nextLiftY, nextAngleX, nextAngleY);
    }

    bool IsConverged(double scale, double liftY, double angleX, double angleY) =>
        Math.Abs(_targetScale - scale) < ScaleEpsilon &&
        Math.Abs(_targetLiftY - liftY) < LiftEpsilon &&
        Math.Abs(_targetAngleX - angleX) < AngleEpsilon &&
        Math.Abs(_targetAngleY - angleY) < AngleEpsilon;

    void ApplyState(double scale, double liftY, double angleX, double angleY) {
        _currentScale = scale;
        _currentLiftY = liftY;
        _currentAngleX = angleX;
        _currentAngleY = angleY;

        _scale.ScaleX = scale;
        _scale.ScaleY = scale;
        _translate.Y = liftY;
        _rotate3D.AngleX = angleX;
        _rotate3D.AngleY = angleY;
    }

    public void Unmount() {
        StopTicking();
        if (_context is not null) {
            _context.PreviewPointerChanged -= OnPointerStateChanged;
            _context.PointerChanged -= OnPointerStateChanged;
        }
        _context = null;
        _model = null;
        _directPointer = null;
        RenderTransform = null;
    }
}

internal sealed class HoverTransformInspector : AppearanceInspector<HoverTransformModifier> {
    readonly FANumberBox _scale, _liftY, _tiltAngle, _smoothness;

    public HoverTransformInspector() {
        _scale = Number("缩放（%）", static (m, v) => m.Scale = v / 100.0,
            HoverTransformModifier.MaxScale * 100, HoverTransformModifier.MinScale * 100);
        _liftY = Number("上浮位移 Y（DIP）", static (m, v) => m.LiftY = v,
            HoverTransformModifier.MaxLiftY, HoverTransformModifier.MinLiftY);
        _tiltAngle = Number("3D 倾角（°）", static (m, v) => m.TiltAngle = v,
            HoverTransformModifier.MaxTiltAngle, HoverTransformModifier.MinTiltAngle);
        _smoothness = Number("平滑度", static (m, v) => m.Smoothness = v,
            HoverTransformModifier.MaxSmoothness, HoverTransformModifier.MinSmoothness);

        var reset = new Button {
            Content = "重置",
            HorizontalAlignment = HorizontalAlignment.Left
        };
        reset.Click += (_, _) => {
            if (Editing is not { } target)
                return;
            target.Scale = HoverTransformModifier.DefaultScale;
            target.LiftY = HoverTransformModifier.DefaultLiftY;
            target.TiltAngle = HoverTransformModifier.DefaultTiltAngle;
            target.Smoothness = HoverTransformModifier.DefaultSmoothness;
        };

        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10, RowSpacing = 8,
                    Children = { _scale, _liftY, _tiltAngle, _smoothness }
                },
                reset
            }
        };
    }

    protected override void ShowValues(HoverTransformModifier target) {
        _scale.Value = target.Scale * 100.0;
        _liftY.Value = target.LiftY;
        _tiltAngle.Value = target.TiltAngle;
        _smoothness.Value = target.Smoothness;
    }
}
