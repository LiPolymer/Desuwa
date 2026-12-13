using System.Text.Json;
using Avalonia;
using Avalonia.Layout;
using Desuwa.CorePlugin.Arrangements.Grid;
using Desuwa.CorePlugin.Arrangements.Stack;
using Desuwa.Framework.Plugins;
using static Desuwa.CorePlugin.CorePlugin;

namespace Desuwa.CorePlugin.Arrangements;

internal static class Layouts {
    internal const double MaxSpacing = 512;

    // Scrollable views need a finite viewport even when measured on an Auto axis.
    internal static Size Viewport(Size available, Size preferred) => new(
        double.IsInfinity(available.Width) ? preferred.Width : available.Width,
        double.IsInfinity(available.Height) ? preferred.Height : available.Height);

    internal static void Register(PluginBuilder builder) {
        builder.Arrangement<GridArrangement>("grid")
            .Catalog("网格布局")
            .Presenter(static layout => new GridPanel(layout))
            .State(write: static (layout, data) => {
                data["columns"] = Columns(layout.Columns);
                data["spacing"] = Spacing(layout.Spacing);
            }, read: static (layout, data) => {
                layout.Columns = Columns(Required<int>(data, "columns"));
                layout.Spacing = Spacing(Required<double>(data, "spacing"));
            })
            .Inspector<GridInspector>("网格设置")
            .PlacementGizmo<GridPlacementGizmo>()
            .Placement(static (layout, child) => layout.GetPlacement(child))
            .State(write: static (placement, data) => {
                if (placement.Cell is { } cell) {
                    Validate(cell);
                    data.Remove("automatic");
                    data["row"] = cell.Row;
                    data["column"] = cell.Column;
                } else {
                    data.Remove("row");
                    data.Remove("column");
                    data["automatic"] = true;
                }
            }, read: static (placement, data) => {
                if (data.ContainsKey("automatic") && Required<bool>(data, "automatic")) {
                    if (data.ContainsKey("row") || data.ContainsKey("column"))
                        throw new JsonException("An automatic grid placement cannot specify a cell.");
                    placement.Cell = null;
                } else {
                    var cell = new GridCell(Required<int>(data, "row"), Required<int>(data, "column"));
                    Validate(cell);
                    placement.Cell = cell;
                }
            })
            .Inspector<GridPlacementInspector>("位置 · 网格布局");

        builder.Arrangement<StackArrangement>("stack")
            .Catalog("堆叠布局")
            .Presenter(static layout => new StackArrangementPresenter(layout))
            .State(write: static (layout, data) => {
                data["orientation"] = layout.Orientation switch {
                    Orientation.Horizontal => "horizontal",
                    Orientation.Vertical => "vertical",
                    _ => throw new JsonException("Invalid stack orientation.")
                };
                data["spacing"] = Spacing(layout.Spacing);
            }, read: static (layout, data) => {
                layout.Orientation = Required<string>(data, "orientation") switch {
                    "horizontal" => Orientation.Horizontal,
                    "vertical" => Orientation.Vertical,
                    _ => throw new JsonException("Invalid stack orientation.")
                };
                layout.Spacing = Spacing(Required<double>(data, "spacing"));
            })
            .Inspector<StackInspector>("堆叠设置");
    }

    static int Columns(int value) => value is >= 1 and <= GridArrangement.MaxColumns
        ? value : throw new JsonException("Invalid grid column count.");

    static double Spacing(double value) => value is >= 0 and <= MaxSpacing
        ? value : throw new JsonException("Invalid layout spacing.");

    static void Validate(GridCell cell) {
        if (!cell.IsValid)
            throw new JsonException("Invalid grid cell.");
    }
}
