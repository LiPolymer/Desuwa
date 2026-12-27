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
            .Field(FreePlacement.HorizontalPinField, static p => p.HorizontalPin, static (p, v) => p.HorizontalPin = v)
            .Field(FreePlacement.VerticalPinField, static p => p.VerticalPin, static (p, v) => p.VerticalPin = v)
            .Field(FreePlacement.LeftField, static p => p.Left, static (p, v) => p.Left = v,
                when: static p => p.HorizontalPin is HorizontalPin.Left or HorizontalPin.Stretch)
            .Field(FreePlacement.RightField, static p => p.Right, static (p, v) => p.Right = v,
                when: static p => p.HorizontalPin is HorizontalPin.Right or HorizontalPin.Stretch)
            .Field(FreePlacement.OffsetXField, static p => p.OffsetX, static (p, v) => p.OffsetX = v,
                when: static p => p.HorizontalPin == HorizontalPin.Center)
            .Field(FreePlacement.RelativeXField, static p => p.RelativeX, static (p, v) => p.RelativeX = v,
                when: static p => p.HorizontalPin == HorizontalPin.Relative)
            .Field(FreePlacement.WidthField, static p => p.Width, static (p, v) => p.Width = v,
                when: static p => p.HorizontalPin != HorizontalPin.Stretch)
            .Field(FreePlacement.TopField, static p => p.Top, static (p, v) => p.Top = v,
                when: static p => p.VerticalPin is VerticalPin.Top or VerticalPin.Stretch)
            .Field(FreePlacement.BottomField, static p => p.Bottom, static (p, v) => p.Bottom = v,
                when: static p => p.VerticalPin is VerticalPin.Bottom or VerticalPin.Stretch)
            .Field(FreePlacement.OffsetYField, static p => p.OffsetY, static (p, v) => p.OffsetY = v,
                when: static p => p.VerticalPin == VerticalPin.Center)
            .Field(FreePlacement.RelativeYField, static p => p.RelativeY, static (p, v) => p.RelativeY = v,
                when: static p => p.VerticalPin == VerticalPin.Relative)
            .Field(FreePlacement.HeightField, static p => p.Height, static (p, v) => p.Height = v,
                when: static p => p.VerticalPin != VerticalPin.Stretch)
            .Inspector<FreePlacementInspector>("位置与尺寸 · 自由布局")
            .MultiInspector<FreePlacementMultiInspector>("对齐、分布与整体偏移");
    }
}
