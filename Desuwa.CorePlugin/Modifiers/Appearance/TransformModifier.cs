using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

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
            .Catalog("变换", "外观", static () => new FASymbolIcon { Symbol = FASymbol.Rotate, FontSize = 16 })
            .Runtime<TransformRuntime>()
            .Gizmo<TransformGizmo>(GizmoActivation.Focused)
            .Inspector<TransformInspector>("变换")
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

    public TransformRuntime() {
        _group = new TransformGroup {
            Children = { _scale, _rotate, _translate }
        };
    }

    public Decorator Mount(TransformModifier model, ModifierContext context) {
        RenderTransform = _group;
        return this;
    }

    public void Update(TransformModifier model) =>
        Apply(model.Rotation, model.ScaleX, model.ScaleY, model.FlipX, model.FlipY,
            model.OffsetX, model.OffsetY, model.OriginX, model.OriginY);

    internal void Preview(double rotation, double scaleX, double scaleY, bool flipX, bool flipY,
        double offsetX, double offsetY, double originX, double originY) =>
        Apply(rotation, scaleX, scaleY, flipX, flipY, offsetX, offsetY, originX, originY);

    void Apply(double rotation, double scaleX, double scaleY, bool flipX, bool flipY,
        double offsetX, double offsetY, double originX, double originY) {
        RenderTransformOrigin = new RelativePoint(originX, originY, RelativeUnit.Relative);
        _scale.ScaleX = scaleX * (flipX ? -1 : 1);
        _scale.ScaleY = scaleY * (flipY ? -1 : 1);
        _rotate.Angle = rotation;
        _translate.X = offsetX;
        _translate.Y = offsetY;
    }

    public void Unmount() => RenderTransform = null;
}

internal sealed class TransformInspector : AppearanceInspector<TransformModifier> {
    readonly Slider _rotationSlider = new() {
        Minimum = -TransformModifier.MaxRotation, Maximum = TransformModifier.MaxRotation,
        TickFrequency = 1, IsSnapToTickEnabled = true,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    readonly FANumberBox _rotation, _scaleX, _scaleY, _offsetX, _offsetY, _originX, _originY;
    readonly CheckBox _lockScale = new() { Content = "锁定比例", VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _flipX = new() { Content = "水平翻转" };
    readonly CheckBox _flipY = new() { Content = "垂直翻转" };

    public TransformInspector() {
        const string rotationLabel = "旋转（°）";
        AutomationProperties.SetName(_rotationSlider, rotationLabel);
        _rotationSlider.ValueChanged += (_, e) => {
            if (Editing is { } model)
                model.Rotation = e.NewValue;
        };
        _rotation = Number(rotationLabel, static (m, v) => m.Rotation = v, TransformModifier.MaxRotation, -TransformModifier.MaxRotation);

        _scaleX = Number("水平缩放", (m, v) => {
            m.ScaleX = v;
            if (_lockScale.IsChecked == true)
                m.ScaleY = v;
        }, TransformModifier.MaxScale, TransformModifier.MinScale);
        _scaleX.SmallChange = 0.1;

        _scaleY = Number("垂直缩放", (m, v) => {
            m.ScaleY = v;
            if (_lockScale.IsChecked == true)
                m.ScaleX = v;
        }, TransformModifier.MaxScale, TransformModifier.MinScale);
        _scaleY.SmallChange = 0.1;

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

        _offsetX = Number("水平偏移（DIP）", static (m, v) => m.OffsetX = v, TransformModifier.MaxOffset, -TransformModifier.MaxOffset);
        _offsetY = Number("垂直偏移（DIP）", static (m, v) => m.OffsetY = v, TransformModifier.MaxOffset, -TransformModifier.MaxOffset);
        _originX = Number("中心 X（%）", static (m, v) => m.OriginX = v / 100, 100);
        _originY = Number("中心 Y（%）", static (m, v) => m.OriginY = v / 100, 100);

        var reset = new Button { Content = "重置", HorizontalAlignment = HorizontalAlignment.Right };
        reset.Click += (_, _) => {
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

        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _rotation, _rotationSlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _scaleX, _scaleY } },
                new WrapPanel { ItemSpacing = 12, LineSpacing = 4, Children = { _lockScale, _flipX, _flipY } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _offsetX, _offsetY } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _originX, _originY } },
                reset
            }
        };
    }

    public override void Mount(TransformModifier target, InspectorContext context) {
        _lockScale.IsChecked = target.ScaleX == target.ScaleY;
        base.Mount(target, context);
    }

    protected override void ShowValues(TransformModifier target) {
        _rotationSlider.Value = _rotation.Value = target.Rotation;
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
