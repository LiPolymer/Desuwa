using System.Text.Json;
using System.Text.Json.Nodes;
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
            .DriveNumber("rotation", "旋转", min: -MaxRotation, max: MaxRotation, unit: "°", clamp: false,
                readBase: static model => model.Rotation,
                minAmount: -MaxRotation, maxAmount: MaxRotation, defaultAmount: 15,
                smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#")
            .DriveVector("scale", "缩放", static model => model.Scale,
                min: MinScale, max: MaxScale, unit: "×", smallChange: 0.05)
            .DriveVector("offset", "偏移", static model => model.Offset,
                min: -MaxOffset, max: MaxOffset, unit: "DIP", smallChange: 2, format: "0.#")
            .DriveVector("origin", "变换中心", static model => model.Origin,
                min: 0, max: 1, unit: "%", displayScale: 100)
            .DriveBool("flipX", "水平翻转", static model => model.FlipX)
            .State(write: static (model, data) => {
                data["rotation"] = Validate(model.Rotation, "rotation", -MaxRotation, MaxRotation);
                data["scale"] = WriteVector(model.Scale, "scale", MinScale, MaxScale);
                data["flipX"] = model.FlipX;
                data["flipY"] = model.FlipY;
                data["offset"] = WriteVector(model.Offset, "offset", -MaxOffset, MaxOffset);
                data["origin"] = WriteVector(model.Origin, "origin", 0, 1);
            }, read: static (model, data) => {
                var rotation = Validate(CorePlugin.Required<double>(data, "rotation"), "rotation", -MaxRotation, MaxRotation);
                var scale = ReadVector(data, "scale", MinScale, MaxScale);
                var flipX = CorePlugin.Required<bool>(data, "flipX");
                var flipY = CorePlugin.Required<bool>(data, "flipY");
                var offset = ReadVector(data, "offset", -MaxOffset, MaxOffset);
                var origin = ReadVector(data, "origin", 0, 1);
                model.Rotation = rotation;
                model.Scale = scale;
                model.FlipX = flipX;
                model.FlipY = flipY;
                model.Offset = offset;
                model.Origin = origin;
            });
    }

    static JsonObject WriteVector(Vector value, string field, double min, double max) => new() {
        ["x"] = Validate(value.X, field, min, max),
        ["y"] = Validate(value.Y, field, min, max)
    };

    static Vector ReadVector(JsonObject data, string field, double min, double max) {
        if (data[field] is not JsonObject value)
            throw new JsonException($"Missing or invalid '{field}'.");
        return new Vector(Validate(CorePlugin.Required<double>(value, "x"), field, min, max),
            Validate(CorePlugin.Required<double>(value, "y"), field, min, max));
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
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
        Apply(_drivers?.GetNumber("rotation", model.Rotation) ?? model.Rotation,
            _drivers?.GetVector("scale", model.Scale) ?? model.Scale,
            _drivers?.GetBool("flipX", model.FlipX) ?? model.FlipX, model.FlipY,
            _drivers?.GetVector("offset", model.Offset) ?? model.Offset,
            _drivers?.GetVector("origin", model.Origin) ?? model.Origin);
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
