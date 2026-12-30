using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Pattern;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Modifiers.Hover;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

[Modifier("shadow", "阴影", "外观")]
public sealed partial class ShadowModifier : Modifier {
    internal const double MaxBlur = 256;
    internal const double MaxOffset = 512;

    static readonly PropertyType<double> BlurType =
        CoreProperties.Dip.WithRange(0, MaxBlur).WithStep(1, largeStep: 5, dragStep: 0.25).WithFormat("0.#");
    static readonly PropertyType<double> OffsetType =
        Properties.Number.WithRange(-MaxOffset, MaxOffset).WithStep(1, largeStep: 5, dragStep: 0.25).WithUnit("DIP").WithFormat("0.#");

    static readonly DriverSlot ColorSlot = DriverSlot.Color("color", "阴影颜色");
    static readonly DriverSlot BlurRadiusSlot = DriverSlot.Number("blurRadius", "模糊半径", 0, MaxBlur, "DIP",
        minAmount: -MaxBlur, maxAmount: MaxBlur, defaultAmount: 12, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");
    static readonly DriverSlot OffsetXSlot = DriverSlot.Number("offsetX", "水平偏移", -MaxOffset, MaxOffset, "DIP",
        minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");
    static readonly DriverSlot OffsetYSlot = DriverSlot.Number("offsetY", "垂直偏移", -MaxOffset, MaxOffset, "DIP",
        minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#");

    [ModelProperty("color", "阴影颜色", PropertyKind.Color, Drivable = true, ShowInInspector = false, Slot = nameof(ColorSlot))]
    public partial Color Color { get; set; } = Color.FromArgb(140, 0, 0, 0);
    [ModelProperty("blurRadius", "模糊半径", Type = nameof(BlurType), Drivable = true, ShowInInspector = false, Slot = nameof(BlurRadiusSlot))]
    public partial double BlurRadius { get; set; } = 18;
    [ModelProperty("offsetX", "水平偏移", Type = nameof(OffsetType), Drivable = true, ShowInInspector = false, Slot = nameof(OffsetXSlot))]
    public partial double OffsetX { get; set; }
    [ModelProperty("offsetY", "垂直偏移", Type = nameof(OffsetType), Drivable = true, ShowInInspector = false, Slot = nameof(OffsetYSlot))]
    public partial double OffsetY { get; set; } = 6;
    [ModelProperty("boxShadow", "盒阴影", PropertyKind.Boolean, ShowInInspector = false)]
    public partial bool BoxShadow { get; set; }
    [ModelProperty("cornerRadius", "圆角", Type = "CoreProperties.CornerRadius", ShowInInspector = false, When = nameof(BoxShadow))]
    public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ShadowModifier, ShadowRuntime>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.SquareShadow, FontSize = 16 })
            .Inspector("阴影", static ui => {
                ui.Row(static row => {
                    row.Field(ColorField, "颜色");
                    row.Field(BlurRadiusField, "模糊半径（DIP）");
                });
                ui.Row(static row => {
                    row.Field(OffsetXField, "水平偏移（DIP）");
                    row.Field(OffsetYField, "垂直偏移（DIP）");
                });
                ui.Row(static row => {
                    row.Field(BoxShadowField, "盒阴影");
                    row.Field(CornerRadiusField, "圆角");
                });
                ui.CustomMulti(static (_, _) => new TextBlock {
                    Text = "盒阴影按圆角矩形绘制外投影，不开启离屏层，可避免破坏内层亚克力模糊。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
            })
            .Ponder("阴影", static ponder => {
                var root = new ContainerElement { Name = "舞台", Overflow = ContainerOverflow.Clip };
                var free = (FreeArrangement)root.Arrangement;

                // 底层网格与几何色块：用于直观对照普通阴影与盒阴影对亚克力模糊的影响（中性灰在浅/深色主题下都清晰）
                var grid = new PatternElement {
                    Name = "网格底纹",
                    Kind = PatternKind.Grid,
                    Pitch = 32,
                    WeightPercent = 5,
                    Color = Color.FromArgb(54, 128, 128, 128)
                };
                root.Children.Add(grid);
                free.GetPlacement(grid).SetFill();

                var backdropShape = new ShapeElement {
                    Name = "参考图形",
                    Kind = ShapeKind.Ellipse,
                    Fill = new SolidSpec(Color.FromArgb(185, 68, 128, 196)),
                    StrokeThickness = 0
                };
                root.Children.Add(backdropShape);
                var shapePlace = free.GetPlacement(backdropShape);
                shapePlace.HorizontalPin = HorizontalPin.Center;
                shapePlace.VerticalPin = VerticalPin.Center;
                shapePlace.OffsetX = 96;
                shapePlace.OffsetY = -58;
                shapePlace.Width = 148;
                shapePlace.Height = 148;

                var card = new ClockElement { Name = "亚克力时钟卡片", Format = "HH:mm" };
                // ModifierChain 从外到内包装（index 0 为最外层）：阴影 → 边框 → 亚克力背景 → 内边距 → 字体
                var shadow = new ShadowModifier {
                    Color = Color.FromArgb(200, 0, 0, 0),
                    BlurRadius = 0,
                    OffsetX = 0,
                    OffsetY = 0,
                    BoxShadow = false,
                    CornerRadius = 14,
                    IsEnabled = false
                };
                card.Modifiers.Add(shadow);
                card.Modifiers.Add(new BorderModifier {
                    Brush = new SolidSpec(Color.FromArgb(64, 255, 255, 255)),
                    Thickness = 1,
                    CornerRadius = 14
                });
                card.Modifiers.Add(new BackgroundModifier {
                    Brush = new AcrylicSpec(Color.FromRgb(36, 42, 52), 0.36, 0.66, Color.FromRgb(44, 50, 60)),
                    CornerRadius = 14
                });
                card.Modifiers.Add(new PaddingModifier { Left = 44, Right = 44, Top = 26, Bottom = 26 });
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
                    .Inspect(shadow)
                    .Related<HoverTransformModifier>()
                    .Section("1. 认识场景", s => {
                        s.FocusElement(card)
                            .ShowTip("演示场景结构", "底层是网格与参考图形，前景卡片叠加了「阴影 → 边框 → 亚克力背景 → 内边距 → 字体」。左侧场景树与右侧修饰器堆栈均可随时点开查看。")
                            .Idle(3.8);
                    })
                    .Section("2. 模糊与偏移", s => {
                        s.Do(() => shadow.IsEnabled = true)
                            .FocusField(shadow, BlurRadiusField)
                            .ShowTip("模糊半径与偏移", "启用默认阴影并拉大模糊半径与垂直偏移；注意普通投影会开启离屏层，导致卡片内的亚克力模糊失效。")
                            .Idle(1.2)
                            .Animate(shadow, BlurRadiusField, 0, 32, 2.0, PonderEasing.CubicOut)
                            .Idle(1.0)
                            .FocusField(shadow, OffsetYField)
                            .Animate(shadow, OffsetYField, 0, 14, 1.5, PonderEasing.CubicOut)
                            .Idle(2.2);
                    })
                    .Section("3. 盒阴影", s => {
                        s.FocusField(shadow, BoxShadowField)
                            .ShowTip("开启盒阴影", "勾选「盒阴影」后，投影直接沿圆角矩形绘制，不再打断内层亚克力对底层网格与图形的毛玻璃模糊。")
                            .Idle(1.3)
                            .Set(shadow, BoxShadowField, true)
                            .Idle(1.8)
                            .FocusField(shadow, CornerRadiusField)
                            .Animate(shadow, CornerRadiusField, 2, 14, 1.8, PonderEasing.CubicInOut)
                            .Idle(2.4);
                    })
                    .Section("4. 动手调整", s => {
                        s.ClearFocus()
                            .HideTip()
                            .AllowInteraction(6.0, "反复切换「盒阴影」或拖动模糊与偏移对比效果", PonderInteractionScope.StageAndInspector);
                    });
            });
    }
}

// DropShadowEffect forces an offscreen SaveLayer that isolates inner BackdropEffect (acrylic).
// BoxShadow paints directly onto the host canvas, keeping inner acrylic backdrops intact.
internal sealed class ShadowRuntime : Border, IModifierRuntime<ShadowModifier> {
    readonly DropShadowEffect _effect = new();
    ShadowModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(ShadowModifier model, ModifierContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(ShadowModifier model) {
        _model = model;
        Apply();
    }

    void Apply() {
        if (_model is not { } model)
            return;
        var color = _drivers?.Get(ShadowModifier.ColorField) ?? model.Color;
        var blur = _drivers?.Get(ShadowModifier.BlurRadiusField) ?? model.BlurRadius;
        var offsetX = _drivers?.Get(ShadowModifier.OffsetXField) ?? model.OffsetX;
        var offsetY = _drivers?.Get(ShadowModifier.OffsetYField) ?? model.OffsetY;

        if (model.BoxShadow) {
            Effect = null;
            CornerRadius = new CornerRadius(model.CornerRadius);
            BoxShadow = new BoxShadows(new BoxShadow {
                Color = color,
                Blur = blur,
                OffsetX = offsetX,
                OffsetY = offsetY
            });
            return;
        }

        BoxShadow = default;
        CornerRadius = default;
        _effect.Color = Color.FromRgb(color.R, color.G, color.B);
        _effect.Opacity = color.A / 255d;
        _effect.BlurRadius = blur;
        _effect.OffsetX = offsetX;
        _effect.OffsetY = offsetY;
        Effect = _effect;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
        Effect = null;
        BoxShadow = default;
        CornerRadius = default;
    }
}
