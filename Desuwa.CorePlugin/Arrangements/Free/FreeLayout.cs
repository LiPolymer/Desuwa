using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal static class FreeLayout {
    internal static void Register(PluginBuilder builder) {
        builder.Arrangement<FreeArrangement>()
            .AuthoringHelp("对孩子调用 place，尺寸和偏移用 DIP。hPin=left/right 取对应边距，center 加 offsetX，relative 的 x=(父宽-width)*relativeX，stretch 用 left/right 推导宽度。vPin 同理对应 top/bottom、offsetY、relativeY。非拉伸时宽高为 null 表示内容尺寸。全铺用 {hPin:'stretch',vPin:'stretch'}。")
            .Presenter(static layout => new FreeArrangementPresenter(layout))
            .PlacementGizmo<FreePlacementGizmo>()
            .PositionChild(static (layout, child, position) => {
                var placement = layout.GetPlacement(child);
                placement.HorizontalPin = HorizontalPin.Left;
                placement.VerticalPin = VerticalPin.Top;
                placement.Left = position.X;
                placement.Top = position.Y;
            })
            .Placement(static (layout, child) => layout.GetPlacement(child))
            .Inspector<FreePlacementInspector>("位置与尺寸 · 自由布局")
            .MultiInspector<FreePlacementMultiInspector>("对齐、分布与整体偏移");
    }
}
