using Desuwa.Framework.Driving;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Pattern;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Hover;

[Modifier("hover-transform", "悬浮微动与 3D 倾角", "交互")]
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

    static readonly DriverSlot ScaleSlot = DriverSlot.Number("scale", "缩放", MinScale, MaxScale, "%", displayScale: 100,
        minAmount: -100, maxAmount: 100, defaultAmount: 0.1, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#");
    static readonly DriverSlot LiftYSlot = DriverSlot.Number("liftY", "上浮位移 Y", MinLiftY, MaxLiftY, "DIP",
        minAmount: -100, maxAmount: 100, defaultAmount: -8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");
    static readonly DriverSlot TiltAngleSlot = DriverSlot.Number("tiltAngle", "3D 倾角", MinTiltAngle, MaxTiltAngle, "°",
        minAmount: -25, maxAmount: 25, defaultAmount: 6, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");
    static readonly DriverSlot SmoothnessSlot = DriverSlot.Number("smoothness", "平滑度", MinSmoothness, MaxSmoothness, "",
        minAmount: -39, maxAmount: 39, defaultAmount: 4, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");

    public override PresentationActivity Activity => Scale != 1 || LiftY != 0 || TiltAngle > 0
        ? PresentationActivity.Pointer : PresentationActivity.Static;

    [ModelProperty("scale", "缩放", Type = nameof(ScaleType), Drivable = true, ShowInInspector = false, Slot = nameof(ScaleSlot))]
    public partial double Scale { get; set; } = DefaultScale;
    [ModelProperty("liftY", "上浮位移 Y", Type = nameof(LiftYType), Drivable = true, ShowInInspector = false, Slot = nameof(LiftYSlot))]
    public partial double LiftY { get; set; } = DefaultLiftY;
    [ModelProperty("tiltAngle", "3D 倾角", Type = nameof(TiltAngleType), Drivable = true, ShowInInspector = false, Slot = nameof(TiltAngleSlot))]
    public partial double TiltAngle { get; set; } = DefaultTiltAngle;
    [ModelProperty("smoothness", "平滑度", Type = nameof(SmoothnessType), Drivable = true, ShowInInspector = false, Slot = nameof(SmoothnessSlot))]
    public partial double Smoothness { get; set; } = DefaultSmoothness;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<HoverTransformModifier, HoverTransformRuntime>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.CubeRotate, FontSize = 16 })
            .SingleInstance()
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
            .Ponder("悬浮微动与 3D 倾角", static ponder => {
                var root = new ContainerElement { Name = "舞台", Overflow = ContainerOverflow.Clip };
                var free = (FreeArrangement)root.Arrangement;

                var dots = new PatternElement {
                    Name = "点阵参考面",
                    Kind = PatternKind.Dots,
                    Pitch = 28,
                    WeightPercent = 8,
                    Color = Color.FromArgb(56, 128, 128, 128)
                };
                root.Children.Add(dots);
                free.GetPlacement(dots).SetFill();

                var card = new ClockElement { Name = "悬浮时钟卡片", Format = "HH:mm" };
                // ModifierChain 从外到内包装（index 0 为最外层）：悬浮微动 → 阴影 → 边框 → 背景 → 内边距 → 字体
                var hover = new HoverTransformModifier {
                    Scale = 1.04,
                    LiftY = -4,
                    TiltAngle = 6,
                    Smoothness = 12
                };
                card.Modifiers.Add(hover);
                card.Modifiers.Add(new ShadowModifier {
                    Color = Color.FromArgb(170, 0, 0, 0),
                    BlurRadius = 26,
                    OffsetY = 12,
                    BoxShadow = true,
                    CornerRadius = 14
                });
                card.Modifiers.Add(new BorderModifier {
                    Brush = new SolidSpec(Color.FromArgb(54, 255, 255, 255)),
                    Thickness = 1,
                    CornerRadius = 14
                });
                card.Modifiers.Add(new BackgroundModifier {
                    Brush = new SolidSpec(Color.FromRgb(44, 46, 52)),
                    CornerRadius = 14
                });
                card.Modifiers.Add(new PaddingModifier { Left = 48, Right = 48, Top = 28, Bottom = 28 });
                card.Modifiers.Add(new TypographyModifier {
                    FontSize = 48,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidSpec(Colors.White)
                });
                root.Children.Add(card);
                var cardPlace = free.GetPlacement(card);
                cardPlace.HorizontalPin = HorizontalPin.Center;
                cardPlace.VerticalPin = VerticalPin.Center;
                cardPlace.OffsetY = -36;

                ponder.Stage(root, size: new Size(640, 440))
                    .Inspect(hover)
                    .Related<ShadowModifier>()
                    .Section("1. 指针微动", s => {
                        s.ShowTip("指针悬浮响应", "指针进入卡片时，同时触发缩放、上浮位移与随鼠标位置变化的 3D 透视倾角。")
                            .Idle(1.1)
                            .MovePointer(new Point(0.16, 0.42), 0.5)
                            .MovePointer(new Point(0.50, 0.42), 0.9)
                            .Idle(0.7)
                            .MovePointer(new Point(0.38, 0.32), 1.1)
                            .MovePointer(new Point(0.62, 0.52), 1.3)
                            .MovePointer(new Point(0.84, 0.42), 0.8)
                            .LeavePointer()
                            .Idle(1.2);
                    })
                    .Section("2. 缩放与上浮", s => {
                        s.MovePointer(new Point(0.50, 0.42), 0.5)
                            .FocusField(hover, ScaleField)
                            .ShowTip("缩放与上浮位移", "分别调大缩放比例和负向 Y 轴位移，可以强化卡片被指针托起的感觉。")
                            .Idle(1.0)
                            .Animate(hover, ScaleField, 1.04, 1.12, 1.8, PonderEasing.CubicOut)
                            .Idle(1.0)
                            .FocusField(hover, LiftYField)
                            .Animate(hover, LiftYField, -4, -14, 1.6, PonderEasing.CubicOut)
                            .Idle(1.8);
                    })
                    .Section("3. 倾角与阻尼", s => {
                        s.FocusField(hover, TiltAngleField)
                            .ShowTip("3D 倾角与平滑度", "提高 3D 倾角增强透视翻转幅度；降低平滑度会让回弹跟随更柔和缓慢。")
                            .Idle(1.1)
                            .Animate(hover, TiltAngleField, 6, 18, 1.6, PonderEasing.CubicOut)
                            .MovePointer(new Point(0.38, 0.32), 1.1)
                            .MovePointer(new Point(0.62, 0.52), 1.3)
                            .FocusField(hover, SmoothnessField)
                            .Set(hover, SmoothnessField, 4)
                            .MovePointer(new Point(0.38, 0.50), 1.3)
                            .LeavePointer()
                            .Idle(1.6);
                    })
                    .Section("4. 动手体验", s => {
                        s.ClearFocus()
                            .HideTip()
                            .AllowInteraction(6.0, "将鼠标划过卡片感受倾角，或调整右侧参数试手感", PonderInteractionScope.StageAndInspector);
                    });
            });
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

        var scale = _drivers?.Get(HoverTransformModifier.ScaleField) ?? model.Scale;
        var liftY = _drivers?.Get(HoverTransformModifier.LiftYField) ?? model.LiftY;
        var tiltAngle = _drivers?.Get(HoverTransformModifier.TiltAngleField) ?? model.TiltAngle;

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
        var smoothness = _drivers?.Get(HoverTransformModifier.SmoothnessField) ?? model.Smoothness;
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
