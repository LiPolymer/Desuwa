using Desuwa.Framework.Driving;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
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

    static readonly PropertyType<double> ScaleType = Properties.Ratio.WithRange(MinScale, MaxScale);
    static readonly PropertyType<double> LiftYType = Properties.Number.WithRange(MinLiftY, MaxLiftY).WithStep(1, largeStep: 5, dragStep: 0.25).WithUnit("DIP").WithFormat("0.#");
    static readonly PropertyType<double> TiltAngleType = Properties.Angle.WithRange(MinTiltAngle, MaxTiltAngle).WithStep(1, largeStep: 5, dragStep: 0.25).WithFormat("0.#");
    static readonly PropertyType<double> SmoothnessType = Properties.Number.WithRange(MinSmoothness, MaxSmoothness).WithStep(1, largeStep: 5, dragStep: 0.25).WithFormat("0.#");

    internal static readonly ModelField<double> ScaleField = new("scale", "缩放",
        ScaleType, DefaultScale, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("scale", "缩放", MinScale, MaxScale, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.1, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> LiftYField = new("liftY", "上浮位移 Y",
        LiftYType, DefaultLiftY, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("liftY", "上浮位移 Y", MinLiftY, MaxLiftY, "DIP",
            minAmount: -100, maxAmount: 100, defaultAmount: -8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> TiltAngleField = new("tiltAngle", "3D 倾角",
        TiltAngleType, DefaultTiltAngle, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("tiltAngle", "3D 倾角", MinTiltAngle, MaxTiltAngle, "°",
            minAmount: -25, maxAmount: 25, defaultAmount: 6, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> SmoothnessField = new("smoothness", "平滑度",
        SmoothnessType, DefaultSmoothness, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("smoothness", "平滑度", MinSmoothness, MaxSmoothness, "",
            minAmount: -39, maxAmount: 39, defaultAmount: 4, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));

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
            .Inspector("悬浮微动与 3D 倾角", static ui => {
                ui.Row(static row => {
                    row.Field(ScaleField, "缩放（%）");
                    row.Field(LiftYField, "上浮位移 Y（DIP）");
                });
                ui.Row(static row => {
                    row.Field(TiltAngleField, "3D 倾角（°）");
                    row.Field(SmoothnessField);
                });
                ui.CustomMulti(static (targets, context) => {
                    var reset = new Button { Content = "重置", HorizontalAlignment = HorizontalAlignment.Left };
                    reset.Click += (_, _) => {
                        using var _ = context.EditSession?.BeginEdit("重置悬浮微动与 3D 倾角");
                        foreach (var model in targets) {
                            model.Scale = DefaultScale;
                            model.LiftY = DefaultLiftY;
                            model.TiltAngle = DefaultTiltAngle;
                            model.Smoothness = DefaultSmoothness;
                        }
                    };
                    return reset;
                });
            })
            .Field(ScaleField, static model => model.Scale, static (model, value) => model.Scale = value)
            .Field(LiftYField, static model => model.LiftY, static (model, value) => model.LiftY = value)
            .Field(TiltAngleField, static model => model.TiltAngle, static (model, value) => model.TiltAngle = value)
            .Field(SmoothnessField, static model => model.Smoothness, static (model, value) => model.Smoothness = value);
    }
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
    IDriverValues? _drivers;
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
        _drivers = context.BindDrivers(_ => UpdateTargets());

        return this;
    }

    public void Update(HoverTransformModifier model) {
        _model = model;
        UpdateTargets();
    }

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

        var scale = _drivers?.Get(HoverTransformModifier.ScaleField, model.Scale) ?? model.Scale;
        var liftY = _drivers?.Get(HoverTransformModifier.LiftYField, model.LiftY) ?? model.LiftY;
        var tiltAngle = _drivers?.Get(HoverTransformModifier.TiltAngleField, model.TiltAngle) ?? model.TiltAngle;

        _targetScale = scale;
        _targetLiftY = liftY;

        if (tiltAngle > 0 && Bounds.Width > 0 && Bounds.Height > 0 && TryGetLocalPointer(out var local)) {
            var nx = Math.Clamp((local.X / Bounds.Width - 0.5) * 2, -1, 1);
            var ny = Math.Clamp((local.Y / Bounds.Height - 0.5) * 2, -1, 1);
            _targetAngleX = -ny * tiltAngle;
            _targetAngleY = nx * tiltAngle;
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
        if (_context?.PointerPositionIn(this) is { } translated) {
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
        var smoothness = _drivers?.Get(HoverTransformModifier.SmoothnessField, model.Smoothness) ?? model.Smoothness;
        var rate = Math.Clamp(smoothness, HoverTransformModifier.MinSmoothness, HoverTransformModifier.MaxSmoothness);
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
        _drivers = null;
        _context = null;
        _model = null;
        _directPointer = null;
        RenderTransform = null;
    }
}
