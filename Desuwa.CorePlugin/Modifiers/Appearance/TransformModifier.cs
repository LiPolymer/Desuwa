using System.Text.Json;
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
    [ObservableProperty] public partial double ScaleX { get; set; } = 1;
    [ObservableProperty] public partial double ScaleY { get; set; } = 1;
    [ObservableProperty] public partial bool FlipX { get; set; }
    [ObservableProperty] public partial bool FlipY { get; set; }
    [ObservableProperty] public partial double OffsetX { get; set; }
    [ObservableProperty] public partial double OffsetY { get; set; }
    [ObservableProperty] public partial double OriginX { get; set; } = 0.5;
    [ObservableProperty] public partial double OriginY { get; set; } = 0.5;

    internal static void Register(PluginBuilder builder) {
        builder.Service(static () => new TransformGizmo.Previews());
        builder.Modifier<TransformModifier>("transform")
            .Catalog("变换", "外观", static () => new FluentIcon { Icon = FluentGlyph.SelectObjectSkew, FontSize = 16 })
            .Runtime<TransformRuntime>()
            .Gizmo<TransformGizmo>(GizmoActivation.Focused)
            .Inspector<TransformInspector>("变换")
            .DriveNumber("rotation", "旋转", min: -MaxRotation, max: MaxRotation, unit: "°", clamp: false,
                minAmount: -MaxRotation, maxAmount: MaxRotation, defaultAmount: 15,
                smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#")
            .DriveNumber("scaleX", "水平缩放", min: MinScale, max: MaxScale, unit: "×",
                minAmount: -2, maxAmount: 2, defaultAmount: 0.1,
                smallChange: 0.05, largeChange: 0.25, dragStep: 0.01, format: "0.##")
            .DriveNumber("scaleY", "垂直缩放", min: MinScale, max: MaxScale, unit: "×",
                minAmount: -2, maxAmount: 2, defaultAmount: 0.1,
                smallChange: 0.05, largeChange: 0.25, dragStep: 0.01, format: "0.##")
            .DriveNumber("offsetX", "水平偏移", min: -MaxOffset, max: MaxOffset, unit: "DIP",
                minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 12,
                smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#")
            .DriveNumber("offsetY", "垂直偏移", min: -MaxOffset, max: MaxOffset, unit: "DIP",
                minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 12,
                smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#")
            .DriveBool("flipX", "水平翻转")
            .State(write: static (model, data) => {
                data["rotation"] = Validate(model.Rotation, "rotation", -MaxRotation, MaxRotation);
                data["scaleX"] = Validate(model.ScaleX, "scaleX", MinScale, MaxScale);
                data["scaleY"] = Validate(model.ScaleY, "scaleY", MinScale, MaxScale);
                data["flipX"] = model.FlipX;
                data["flipY"] = model.FlipY;
                data["offsetX"] = Validate(model.OffsetX, "offsetX", -MaxOffset, MaxOffset);
                data["offsetY"] = Validate(model.OffsetY, "offsetY", -MaxOffset, MaxOffset);
                data["originX"] = Validate(model.OriginX, "originX", 0, 1);
                data["originY"] = Validate(model.OriginY, "originY", 0, 1);
            }, read: static (model, data) => {
                var rotation = Validate(CorePlugin.Required<double>(data, "rotation"), "rotation", -MaxRotation, MaxRotation);
                var scaleX = Validate(CorePlugin.Required<double>(data, "scaleX"), "scaleX", MinScale, MaxScale);
                var scaleY = Validate(CorePlugin.Required<double>(data, "scaleY"), "scaleY", MinScale, MaxScale);
                var flipX = CorePlugin.Required<bool>(data, "flipX");
                var flipY = CorePlugin.Required<bool>(data, "flipY");
                var offsetX = Validate(CorePlugin.Required<double>(data, "offsetX"), "offsetX", -MaxOffset, MaxOffset);
                var offsetY = Validate(CorePlugin.Required<double>(data, "offsetY"), "offsetY", -MaxOffset, MaxOffset);
                var originX = Validate(CorePlugin.Required<double>(data, "originX"), "originX", 0, 1);
                var originY = Validate(CorePlugin.Required<double>(data, "originY"), "originY", 0, 1);
                model.Rotation = rotation;
                model.ScaleX = scaleX;
                model.ScaleY = scaleY;
                model.FlipX = flipX;
                model.FlipY = flipY;
                model.OffsetX = offsetX;
                model.OffsetY = offsetY;
                model.OriginX = originX;
                model.OriginY = originY;
            });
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
        _drivers = context.BindDrivers(ApplyEvaluated);
        return this;
    }

    public void Update(TransformModifier model) {
        _model = model;
        if (_drivers != null)
            _drivers.Suspended = false;
        ApplyEvaluated();
    }

    internal void Preview(double rotation, double scaleX, double scaleY, bool flipX, bool flipY,
        double offsetX, double offsetY, double originX, double originY) {
        if (_drivers != null)
            _drivers.Suspended = true;
        Apply(rotation, scaleX, scaleY, flipX, flipY, offsetX, offsetY, originX, originY);
    }

    void ApplyEvaluated() {
        if (_model is not { } model)
            return;
        double rotation = _drivers != null ? _drivers.GetNumber("rotation", model.Rotation) : model.Rotation;
        double scaleX = _drivers != null ? _drivers.GetNumber("scaleX", model.ScaleX) : model.ScaleX;
        double scaleY = _drivers != null ? _drivers.GetNumber("scaleY", model.ScaleY) : model.ScaleY;
        double offsetX = _drivers != null ? _drivers.GetNumber("offsetX", model.OffsetX) : model.OffsetX;
        double offsetY = _drivers != null ? _drivers.GetNumber("offsetY", model.OffsetY) : model.OffsetY;
        bool flipX = _drivers != null ? _drivers.GetBool("flipX", model.FlipX) : model.FlipX;
        Apply(rotation, scaleX, scaleY, flipX, model.FlipY, offsetX, offsetY, model.OriginX, model.OriginY);
    }

    void Apply(double rotation, double scaleX, double scaleY, bool flipX, bool flipY,
        double offsetX, double offsetY, double originX, double originY) {
        RenderTransformOrigin = new RelativePoint(originX, originY, RelativeUnit.Relative);
        _scale.ScaleX = scaleX * (flipX ? -1 : 1);
        _scale.ScaleY = scaleY * (flipY ? -1 : 1);
        _rotate.Angle = rotation;
        _translate.X = offsetX;
        _translate.Y = offsetY;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
        RenderTransform = null;
    }
}

internal sealed partial class TransformInspector : AppearanceInspector<TransformModifier> {
    readonly ScrubNumber _scaleX, _scaleY, _offsetX, _offsetY, _originX, _originY;
    readonly Decorator _scaleXDriverHost = new(), _scaleYDriverHost = new(), _offsetXDriverHost = new(), _offsetYDriverHost = new();

    public TransformInspector() {
        InitializeComponent();
        _rotation.Minimum = -TransformModifier.MaxRotation;
        _rotation.Maximum = TransformModifier.MaxRotation;
        _rotation.ValueChanged += (_, e) => {
            if (Editing is { } model)
                model.Rotation = e.NewValue;
        };

        _scaleX = AxisField("水平缩放", TransformModifier.MinScale, TransformModifier.MaxScale, (m, v) => {
            m.ScaleX = v;
            if (_lockScale.IsChecked == true)
                m.ScaleY = v;
        });

        _scaleY = AxisField("垂直缩放", TransformModifier.MinScale, TransformModifier.MaxScale, (m, v) => {
            m.ScaleY = v;
            if (_lockScale.IsChecked == true)
                m.ScaleX = v;
        });
        _scaleX.SmallChange = _scaleY.SmallChange = 0.1;
        _scaleX.LargeChange = _scaleY.LargeChange = 1;
        _scaleX.DragStep = _scaleY.DragStep = 0.01;

        _lockScale.IsCheckedChanged += (_, _) => {
            if (Editing is { } target && _lockScale.IsChecked == true)
                target.ScaleY = target.ScaleX;
        };
        _flipX.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.FlipX = _flipX.IsChecked == true;
        };
        _flipY.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.FlipY = _flipY.IsChecked == true;
        };

        _offsetX = AxisField("水平偏移（DIP）", -TransformModifier.MaxOffset, TransformModifier.MaxOffset, static (m, v) => m.OffsetX = v);
        _offsetY = AxisField("垂直偏移（DIP）", -TransformModifier.MaxOffset, TransformModifier.MaxOffset, static (m, v) => m.OffsetY = v);
        _offsetX.ShowFill = _offsetY.ShowFill = false;
        _originX = AxisField("中心 X（%）", 0, 100, static (m, v) => m.OriginX = v / 100);
        _originY = AxisField("中心 Y（%）", 0, 100, static (m, v) => m.OriginY = v / 100);

        ResetButton.Click += (_, _) => {
            if (Editing is not { } target)
                return;
            target.Rotation = 0;
            target.ScaleX = 1;
            target.ScaleY = 1;
            target.FlipX = false;
            target.FlipY = false;
            target.OffsetX = 0;
            target.OffsetY = 0;
            target.OriginX = 0.5;
            target.OriginY = 0.5;
        };

        ScaleXHost.Child = WrapField(_scaleX, _scaleXDriverHost);
        ScaleYHost.Child = WrapField(_scaleY, _scaleYDriverHost);
        OffsetXHost.Child = WrapField(_offsetX, _offsetXDriverHost);
        OffsetYHost.Child = WrapField(_offsetY, _offsetYDriverHost);
        OriginXHost.Child = _originX;
        OriginYHost.Child = _originY;
    }

    static Grid WrapField(Control field, Decorator driverHost) {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 3 };
        Grid.SetColumn(driverHost, 1);
        grid.Children.Add(field);
        grid.Children.Add(driverHost);
        return grid;
    }

    ScrubNumber AxisField(string label, double min, double max, Action<TransformModifier, double> commit) =>
        ScrubField(label, min, max, commit, inlineLabel: false);

    public override void Mount(TransformModifier target, InspectorContext context) {
        _lockScale.IsChecked = target.ScaleX == target.ScaleY;
        base.Mount(target, context);
        RotationDriverHost.Child = context.CreateDriverButton(target, "rotation");
        _scaleXDriverHost.Child = context.CreateDriverButton(target, "scaleX");
        _scaleYDriverHost.Child = context.CreateDriverButton(target, "scaleY");
        _offsetXDriverHost.Child = context.CreateDriverButton(target, "offsetX");
        _offsetYDriverHost.Child = context.CreateDriverButton(target, "offsetY");
    }

    protected override void Detach() {
        RotationDriverHost.Child = null;
        _scaleXDriverHost.Child = null;
        _scaleYDriverHost.Child = null;
        _offsetXDriverHost.Child = null;
        _offsetYDriverHost.Child = null;
    }

    protected override void ShowValues(TransformModifier target) {
        _rotation.Value = target.Rotation;
        _scaleX.Value = target.ScaleX;
        _scaleY.Value = target.ScaleY;
        _flipX.IsChecked = target.FlipX;
        _flipY.IsChecked = target.FlipY;
        _offsetX.Value = target.OffsetX;
        _offsetY.Value = target.OffsetY;
        _originX.Value = target.OriginX * 100;
        _originY.Value = target.OriginY * 100;
    }
}
