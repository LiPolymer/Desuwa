using System.Text.Json;
using Avalonia;
using Avalonia.Layout;
using Desuwa.CorePlugin.Arrangements.Free;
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
        FreeLayout.Register(builder);

        builder.Arrangement<GridArrangement>("grid")
            .Catalog("网格布局")
            .Presenter(static layout => new GridPanel(layout))
            .State(write: static (layout, data) => {
                data.Remove("spacing");
                data["columns"] = Columns(layout.Columns);
                data["columnSizing"] = layout.ColumnSizing switch {
                    GridColumnSizing.UniformAuto => "auto",
                    GridColumnSizing.EqualStretch => "stretch",
                    _ => throw new JsonException("Invalid grid column sizing.")
                };
                data["columnSpacing"] = Spacing(layout.ColumnSpacing);
                data["rowSpacing"] = Spacing(layout.RowSpacing);
            }, read: static (layout, data) => {
                layout.Columns = Columns(Required<int>(data, "columns"));
                layout.ColumnSizing = data["columnSizing"] == null
                    ? GridColumnSizing.UniformAuto
                    : Required<string>(data, "columnSizing") switch {
                        "auto" => GridColumnSizing.UniformAuto,
                        "stretch" => GridColumnSizing.EqualStretch,
                        _ => throw new JsonException("Invalid grid column sizing.")
                    };
                if (data.ContainsKey("columnSpacing") || data.ContainsKey("rowSpacing")) {
                    layout.ColumnSpacing = data["columnSpacing"] == null ? 8 : Spacing(Required<double>(data, "columnSpacing"));
                    layout.RowSpacing = data["rowSpacing"] == null ? 8 : Spacing(Required<double>(data, "rowSpacing"));
                } else {
                    var spacing = Spacing(Required<double>(data, "spacing"));
                    layout.ColumnSpacing = spacing;
                    layout.RowSpacing = spacing;
                }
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
            .Presenter(static (layout, context) => new StackArrangementPresenter(layout, context))
            .DriveNumber("spacing", "间距", min: 0, max: MaxSpacing, unit: "DIP", defaultAmount: 8,
                readBase: static layout => layout.Spacing)
            .State(write: static (layout, data) => {
                data["orientation"] = layout.Orientation switch {
                    Orientation.Horizontal => "horizontal",
                    Orientation.Vertical => "vertical",
                    _ => throw new JsonException("Invalid stack orientation.")
                };
                data["spacing"] = Spacing(layout.Spacing);
                data["crossAlignment"] = layout.CrossAlignment switch {
                    StackCrossAlignment.Stretch => "stretch",
                    StackCrossAlignment.Start => "start",
                    StackCrossAlignment.Center => "center",
                    StackCrossAlignment.End => "end",
                    _ => throw new JsonException("Invalid stack cross alignment.")
                };
            }, read: static (layout, data) => {
                layout.Orientation = Required<string>(data, "orientation") switch {
                    "horizontal" => Orientation.Horizontal,
                    "vertical" => Orientation.Vertical,
                    _ => throw new JsonException("Invalid stack orientation.")
                };
                layout.Spacing = Spacing(Required<double>(data, "spacing"));
                layout.CrossAlignment = data["crossAlignment"] == null
                    ? StackCrossAlignment.Stretch
                    : Required<string>(data, "crossAlignment") switch {
                        "stretch" => StackCrossAlignment.Stretch,
                        "start" => StackCrossAlignment.Start,
                        "center" => StackCrossAlignment.Center,
                        "end" => StackCrossAlignment.End,
                        _ => throw new JsonException("Invalid stack cross alignment.")
                    };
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
