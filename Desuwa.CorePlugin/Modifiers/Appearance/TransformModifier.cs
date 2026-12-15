using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed class TransformModifier : PropertyModifier {
    internal const double MaxRotation = 180;
    internal const double MinScale = 0.1;
    internal const double MaxScale = 5;
    internal const double MaxOffset = 4096;

    public NumberProperty Rotation { get; }
    public NumberProperty ScaleX { get; }
    public NumberProperty ScaleY { get; }
    public ToggleProperty FlipX { get; }
    public ToggleProperty FlipY { get; }
    public NumberProperty OffsetX { get; }
    public NumberProperty OffsetY { get; }
    public NumberProperty OriginX { get; }
    public NumberProperty OriginY { get; }

    public TransformModifier() {
        Rotation = Properties.Number("rotation", "旋转", -MaxRotation, MaxRotation, 0, "°", slider: true);
        ScaleX = Properties.Number("scaleX", "水平缩放", MinScale, MaxScale, 1, step: 0.1);
        ScaleY = Properties.Number("scaleY", "垂直缩放", MinScale, MaxScale, 1, step: 0.1);
        FlipX = Properties.Toggle("flipX", "水平翻转");
        FlipY = Properties.Toggle("flipY", "垂直翻转");
        OffsetX = Properties.Number("offsetX", "水平偏移", -MaxOffset, MaxOffset, 0, "DIP");
        OffsetY = Properties.Number("offsetY", "垂直偏移", -MaxOffset, MaxOffset, 0, "DIP");
        OriginX = Properties.Percent("originX", "中心 X", 0.5);
        OriginY = Properties.Percent("originY", "中心 Y", 0.5);
    }

    internal static void Register(PluginBuilder builder) {
        builder.Service(static () => new TransformGizmo.Previews());
        builder.PropertyModifier<TransformModifier>("transform")
            .Catalog("变换", "外观", static () => new FASymbolIcon { Symbol = FASymbol.Rotate, FontSize = 16 })
            .Runtime<TransformRuntime>()
            .Gizmo<TransformGizmo>(GizmoActivation.Focused)
            .Inspector<TransformInspector>("变换");
    }
}

internal readonly record struct TransformPose(
    double Rotation, double ScaleX, double ScaleY, bool FlipX, bool FlipY,
    double OffsetX, double OffsetY, double OriginX, double OriginY) {
    internal static TransformPose From(TransformModifier m, PropertyFrame frame) =>
        new(frame[m.Rotation], frame[m.ScaleX], frame[m.ScaleY], frame[m.FlipX], frame[m.FlipY],
            frame[m.OffsetX], frame[m.OffsetY], frame[m.OriginX], frame[m.OriginY]);
}

internal sealed class TransformRuntime : PropertyLayer<TransformModifier> {
    readonly ScaleTransform _scale = new();
    readonly RotateTransform _rotate = new();
    readonly TranslateTransform _translate = new();

    public TransformRuntime() => RenderTransform = new TransformGroup { Children = { _scale, _rotate, _translate } };

    TransformPose? _preview;

    internal void Preview(TransformPose? pose) {
        _preview = pose;
        RefreshSample();
    }

    protected override void Apply(TransformModifier model, PropertyFrame frame) {
        // A live minute tick must not displace the pointer's temporary pose.
        var pose = _preview ?? TransformPose.From(model, frame);
        RenderTransformOrigin = new RelativePoint(pose.OriginX, pose.OriginY, RelativeUnit.Relative);
        _scale.ScaleX = pose.ScaleX * (pose.FlipX ? -1 : 1);
        _scale.ScaleY = pose.ScaleY * (pose.FlipY ? -1 : 1);
        _rotate.Angle = pose.Rotation;
        _translate.X = pose.OffsetX;
        _translate.Y = pose.OffsetY;
    }
}

internal sealed class TransformInspector : PropertyInspector<TransformModifier> {
    readonly CheckBox _lockScale = new() { Content = "锁定比例" };
    readonly Button _reset = new() { HorizontalAlignment = HorizontalAlignment.Right };

    protected override Control Build(TransformModifier model) {
        _lockScale.IsChecked = model.ScaleX.Literal == model.ScaleY.Literal;
        _lockScale.IsCheckedChanged += (_, _) => {
            if (_lockScale.IsChecked == true)
                model.ScaleY.Edit(default, model.ScaleX.Literal);
        };
        _reset.Click += (_, _) => model.Properties.Reset();

        Control Scale(NumberProperty axis, NumberProperty other) => Number(axis, (frame, value) => {
            if (_lockScale.IsChecked == true)
                other.Edit(frame, value);
        });

        static Control Pair(Control x, Control y) =>
            new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { x, y } };

        return new StackPanel {
            Spacing = 8,
            Children = {
                Number(model.Rotation),
                Pair(Scale(model.ScaleX, model.ScaleY), Scale(model.ScaleY, model.ScaleX)),
                new WrapPanel { ItemSpacing = 12, LineSpacing = 4,
                    Children = { _lockScale, Toggle(model.FlipX), Toggle(model.FlipY) } },
                Pair(Number(model.OffsetX), Number(model.OffsetY)),
                Pair(Number(model.OriginX), Number(model.OriginY)),
                _reset
            }
        };
    }

    protected override void RefreshCustom(TransformModifier model, PropertyFrame frame) {
        // Two independently animated axes must never write keys into one another.
        _lockScale.IsEnabled = !model.ScaleX.IsBound && !model.ScaleY.IsBound;
        if (!_lockScale.IsEnabled)
            _lockScale.IsChecked = false;
        ToolTip.SetTip(_lockScale, _lockScale.IsEnabled ? null : "缩放已绑定时间，两个方向独立编辑");
        _reset.Content = model.Properties.HasBindings ? "清除绑定并重置变换" : "重置变换";
    }
}
