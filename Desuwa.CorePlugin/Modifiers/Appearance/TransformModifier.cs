using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class TransformModifier : Modifier {
    internal const double MaxRotation = 180;
    internal const double MinScale = 0.1;
    internal const double MaxScale = 5;
    internal const double MaxOffset = 4096;

    static readonly PropertyType<double> RotationType =
        Properties.Angle.WithRange(-MaxRotation, MaxRotation, clamp: false).WithStep(5, largeStep: 15, dragStep: 0.5).WithFormat("0.#");
    static readonly PropertyType<Vector> ScaleType =
        Properties.Vector2.WithRange(MinScale, MaxScale).WithStep(0.1, largeStep: 1, dragStep: 0.01)
            .WithUnit("×").WithFormat("0.##").WithRatioLock(true);
    static readonly PropertyType<Vector> OffsetType =
        Properties.Vector2.WithRange(-MaxOffset, MaxOffset).WithStep(1, largeStep: 10, dragStep: 1).WithUnit("DIP").WithFormat("0.#");
    static readonly PropertyType<Vector> OriginType =
        Properties.RelativePoint.WithRange(0, 1);

    internal static readonly ModelField<double> RotationField = new("rotation", "旋转",
        RotationType, 0.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("rotation", "旋转", -MaxRotation, MaxRotation, "°", clamp: false,
            minAmount: -MaxRotation, maxAmount: MaxRotation, defaultAmount: 15,
            smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<Vector> ScaleField = new("scale", "缩放",
        ScaleType, new(1, 1), drivable: true, showInInspector: false,
        slot: DriverSlot.Vector2("scale", "缩放", MinScale, MaxScale, "×", smallChange: 0.05));
    internal static readonly ModelField<Vector> OffsetField = new("offset", "偏移",
        OffsetType, default, drivable: true, showInInspector: false,
        slot: DriverSlot.Vector2("offset", "偏移", -MaxOffset, MaxOffset, "DIP", smallChange: 2, format: "0.#"));
    internal static readonly ModelField<Vector> OriginField = new("origin", "变换中心",
        OriginType, new(0.5, 0.5), drivable: true, showInInspector: false,
        slot: DriverSlot.Vector2("origin", "变换中心", 0, 1, "%", displayScale: 100));
    internal static readonly ModelField<bool> FlipXField = new("flipX", "水平翻转",
        Properties.Boolean, false, drivable: true, showInInspector: false,
        slot: DriverSlot.Bool("flipX", "水平翻转"));
    internal static readonly ModelField<bool> FlipYField = new("flipY", "垂直翻转",
        Properties.Boolean, false, showInInspector: false);

    [ObservableProperty] public partial double Rotation { get; set; }
    [ObservableProperty] public partial Vector Scale { get; set; } = new(1, 1);
    [ObservableProperty] public partial bool FlipX { get; set; }
    [ObservableProperty] public partial bool FlipY { get; set; }
    [ObservableProperty] public partial Vector Offset { get; set; }
    [ObservableProperty] public partial Vector Origin { get; set; } = new(0.5, 0.5);

    internal static void Register(PluginBuilder builder) {
        builder.Service(static () => new TransformGizmo.Previews());
        builder.Modifier<TransformModifier>("transform")
            .Catalog("变换", "外观", static () => new FluentIcon { Icon = FluentGlyph.SelectObjectSkew, FontSize = 16 })
            .Runtime<TransformRuntime>()
            .Gizmo<TransformGizmo>(GizmoActivation.Focused)
            .Inspector("变换", static ui => {
                ui.Field(RotationField, "旋转（°）");
                ui.Field(ScaleField, "缩放 ×");
                ui.Field(OffsetField, "偏移 DIP");
                ui.Field(OriginField, "中心 %");
                ui.Row(static row => {
                    row.Field(FlipXField, "水平翻转");
                    row.Field(FlipYField, "垂直翻转");
                });
                ui.CustomMulti(static (targets, context) => {
                    var reset = new Button { Content = "重置", HorizontalAlignment = HorizontalAlignment.Right };
                    reset.Click += (_, _) => {
                        using var _ = context.EditSession?.BeginEdit("重置变换");
                        foreach (var target in targets) {
                            target.Rotation = 0;
                            target.Scale = new Vector(1, 1);
                            target.FlipX = false;
                            target.FlipY = false;
                            target.Offset = default;
                            target.Origin = new Vector(0.5, 0.5);
                        }
                    };
                    return reset;
                });
            })
            .Field(RotationField, static model => model.Rotation, static (model, value) => model.Rotation = value)
            .Field(ScaleField, static model => model.Scale, static (model, value) => model.Scale = value)
            .Field(OffsetField, static model => model.Offset, static (model, value) => model.Offset = value)
            .Field(OriginField, static model => model.Origin, static (model, value) => model.Origin = value)
            .Field(FlipXField, static model => model.FlipX, static (model, value) => model.FlipX = value)
            .Field(FlipYField, static model => model.FlipY, static (model, value) => model.FlipY = value);
    }
}

internal sealed class TransformRuntime : Decorator, IModifierRuntime<TransformModifier> {
    readonly ScaleTransform _scale = new();
    readonly RotateTransform _rotate = new();
    readonly TranslateTransform _translate = new();
    readonly TransformGroup _group;
    TransformModifier? _model;
    IDriverValues? _drivers;

    public TransformRuntime() {
        _group = new TransformGroup {
            Children = { _scale, _rotate, _translate }
        };
    }

    public Decorator Mount(TransformModifier model, ModifierContext context) {
        _model = model;
        RenderTransform = _group;
        _drivers = context.BindDrivers(_ => ApplyEvaluated());
        return this;
    }

    public void Update(TransformModifier model) {
        _model = model;
        if (_drivers != null)
            _drivers.Suspended = false;
        ApplyEvaluated();
    }

    internal void Preview(double rotation, Vector scale, bool flipX, bool flipY, Vector offset, Vector origin) {
        if (_drivers != null)
            _drivers.Suspended = true;
        Apply(rotation, scale, flipX, flipY, offset, origin);
    }

    void ApplyEvaluated() {
        if (_model is not { } model)
            return;
        Apply(_drivers?.Get(TransformModifier.RotationField, model.Rotation) ?? model.Rotation,
            _drivers?.Get(TransformModifier.ScaleField, model.Scale) ?? model.Scale,
            _drivers?.Get(TransformModifier.FlipXField, model.FlipX) ?? model.FlipX, model.FlipY,
            _drivers?.Get(TransformModifier.OffsetField, model.Offset) ?? model.Offset,
            _drivers?.Get(TransformModifier.OriginField, model.Origin) ?? model.Origin);
    }

    void Apply(double rotation, Vector scale, bool flipX, bool flipY, Vector offset, Vector origin) {
        RenderTransformOrigin = new RelativePoint(origin.X, origin.Y, RelativeUnit.Relative);
        _scale.ScaleX = flipX ? -scale.X : scale.X;
        _scale.ScaleY = flipY ? -scale.Y : scale.Y;
        _rotate.Angle = rotation;
        _translate.X = offset.X;
        _translate.Y = offset.Y;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
        RenderTransform = null;
    }
}
