using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal static class FreeLayout {
    internal static void Register(PluginBuilder builder) {
        builder.Arrangement<FreeArrangement>("free")
            .Catalog("自由布局")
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
