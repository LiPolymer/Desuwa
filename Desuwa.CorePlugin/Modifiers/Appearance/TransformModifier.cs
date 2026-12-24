using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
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

    internal static readonly ModelField<double> RotationField = new("rotation", "旋转", 0, -MaxRotation, MaxRotation,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("rotation", "旋转", -MaxRotation, MaxRotation, "°", clamp: false,
            minAmount: -MaxRotation, maxAmount: MaxRotation, defaultAmount: 15,
            smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<Vector> ScaleField = new("scale", "缩放", new(1, 1), MinScale, MaxScale,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Vector2("scale", "缩放", MinScale, MaxScale, "×", smallChange: 0.05));
    internal static readonly ModelField<Vector> OffsetField = new("offset", "偏移", default, -MaxOffset, MaxOffset,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Vector2("offset", "偏移", -MaxOffset, MaxOffset, "DIP", smallChange: 2, format: "0.#"));
    internal static readonly ModelField<Vector> OriginField = new("origin", "变换中心", new(0.5, 0.5), 0, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Vector2("origin", "变换中心", 0, 1, "%", displayScale: 100));
    internal static readonly ModelField<bool> FlipXField = new("flipX", "水平翻转", false,
        Drivable: true, ShowInInspector: false, Slot: DriverSlot.Bool("flipX", "水平翻转"));
    internal static readonly ModelField<bool> FlipYField = new("flipY", "垂直翻转", false, ShowInInspector: false);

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
            .Inspector<TransformInspector>("变换")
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

internal sealed partial class TransformInspector : AppearanceInspector<TransformModifier> {
    readonly VectorField _scale = new(TransformModifier.MinScale, TransformModifier.MaxScale, step: 0.1, allowRatio: true,
        createAxis: static label => new ScrubNumber { Label = label, LargeChange = 1, DragStep = 0.01 },
        lockIcon: new FluentIcon { Icon = FluentGlyph.Link, FontSize = 14 });
    readonly VectorField _offset = new(-TransformModifier.MaxOffset, TransformModifier.MaxOffset,
        createAxis: static label => new ScrubNumber { Label = label, ShowFill = false });
    readonly VectorField _origin = new(0, 1, displayScale: 100,
        createAxis: static label => new ScrubNumber { Label = label });

    public TransformInspector() {
        InitializeComponent();
        _rotation.Minimum = -TransformModifier.MaxRotation;
        _rotation.Maximum = TransformModifier.MaxRotation;
        _rotation.ValueChanged += (_, e) => {
            if (Editing is { } model)
                model.Rotation = e.NewValue;
        };

        ScaleHost.Children.Add(_scale);
        OffsetHost.Children.Add(_offset);
        OriginHost.Children.Add(_origin);
        _scale.Edited += value => {
            if (Editing is { } target)
                target.Scale = value;
        };
        _offset.Edited += value => {
            if (Editing is { } target)
                target.Offset = value;
        };
        _origin.Edited += value => {
            if (Editing is { } target)
                target.Origin = value;
        };
        _flipX.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.FlipX = _flipX.IsChecked == true;
        };
        _flipY.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.FlipY = _flipY.IsChecked == true;
        };

        ResetButton.Click += (_, _) => {
            if (Editing is not { } target)
                return;
            target.Rotation = 0;
            target.Scale = new Vector(1, 1);
            target.FlipX = false;
            target.FlipY = false;
            target.Offset = default;
            target.Origin = new Vector(0.5, 0.5);
        };
    }

    public override void Mount(TransformModifier target, InspectorContext context) {
        FieldHost.Identify(_flipY, target, TransformModifier.FlipYField.Id);
        _scale.IsRatioLocked = target.Scale.X == target.Scale.Y;
        base.Mount(target, context);
    }

    protected override void ShowValues(TransformModifier target) {
        _rotation.Value = target.Rotation;
        _scale.Value = target.Scale;
        _flipX.IsChecked = target.FlipX;
        _flipY.IsChecked = target.FlipY;
        _offset.Value = target.Offset;
        _origin.Value = target.Origin;
    }
}
