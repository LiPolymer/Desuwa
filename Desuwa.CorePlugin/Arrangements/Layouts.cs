using Avalonia;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Arrangements.Grid;
using Desuwa.CorePlugin.Arrangements.Stack;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Arrangements;

internal static class Layouts {
    internal const double MaxSpacing = 512;

    // Scrollable views need a finite viewport even when measured on an Auto axis.
    internal static Size Viewport(Size available, Size preferred) => new(
        double.IsInfinity(available.Width) ? preferred.Width : available.Width,
        double.IsInfinity(available.Height) ? preferred.Height : available.Height);

    internal static void Register(PluginBuilder builder) {
        FreeLayout.Register(builder);

        builder.Arrangement<GridArrangement>("grid")
            .Catalog("网格布局")
            .Presenter(static (layout, context) => new GridPanel(layout, context))
            .Inspector("网格设置", static ui => {
                ui.Row(static r => {
                    r.Field(GridArrangement.ColumnsField);
                    r.Field(GridArrangement.ColumnSizingField);
                });
                ui.Row(static r => {
                    r.Field(GridArrangement.ColumnSpacingField, "列距（DIP）");
                    r.Field(GridArrangement.RowSpacingField, "行距（DIP）");
                });
            })
            .PlacementGizmo<GridPlacementGizmo>()
            .Placement(static (layout, child) => layout.GetPlacement(child))
            .Inspector<GridPlacementInspector>("位置 · 网格布局");

        builder.Arrangement<StackArrangement>("stack")
            .Catalog("堆叠布局")
            .Presenter(static (layout, context) => new StackArrangementPresenter(layout, context))
            .Inspector("堆叠设置", static ui => {
                ui.Row(static r => {
                    r.Field(StackArrangement.OrientationField);
                    r.Field(StackArrangement.SpacingField, "间距（DIP）");
                });
                ui.CustomMulti(static (targets, context) => StackCrossEditor.Create(targets, context.Lifetime));
            });
    }
}
