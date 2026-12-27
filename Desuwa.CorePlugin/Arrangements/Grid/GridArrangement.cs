using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Arrangements.Grid;

public enum GridColumnSizing {
    UniformAuto,
    EqualStretch
}

public sealed partial class GridArrangement : Arrangement<GridPlacement> {
    internal const int MaxColumns = 64;
    internal const int MaxRows = 1_000_000;

    internal static readonly ModelField<int> ColumnsField = new(
        "columns", "自动列数", Properties.Integer.WithRange(1, MaxColumns), 4);
    internal static readonly ModelField<GridColumnSizing> ColumnSizingField = new(
        "columnSizing", "列宽模式",
        Properties.Enum(
            (GridColumnSizing.UniformAuto, "自适应子项"),
            (GridColumnSizing.EqualStretch, "等分容器宽度")),
        GridColumnSizing.UniformAuto);
    internal static readonly ModelField<double> ColumnSpacingField = new(
        "columnSpacing", "列距",
        Properties.Length.WithRange(0, Layouts.MaxSpacing).WithUnit("DIP"), 8.0,
        drivable: true);
    internal static readonly ModelField<double> RowSpacingField = new(
        "rowSpacing", "行距",
        Properties.Length.WithRange(0, Layouts.MaxSpacing).WithUnit("DIP"), 8.0,
        drivable: true);

    [ObservableProperty] public partial int Columns { get; set; } = 4;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScrollAxes))]
    public partial GridColumnSizing ColumnSizing { get; set; } = GridColumnSizing.UniformAuto;
    [ObservableProperty] public partial double ColumnSpacing { get; set; } = 8;
    [ObservableProperty] public partial double RowSpacing { get; set; } = 8;

    public override ScrollAxes ScrollAxes =>
        ColumnSizing == GridColumnSizing.EqualStretch ? ScrollAxes.Vertical : ScrollAxes.Both;
}

public readonly record struct GridCell(int Row, int Column) {
    internal bool IsValid => Row is >= 0 and < GridArrangement.MaxRows &&
        Column is >= 0 and < GridArrangement.MaxColumns;
}

public sealed partial class GridPlacement : Placement {
    internal static readonly ModelField<GridCell?> CellField = new(
        "cell", "单元格",
        Properties.Custom(
            new PropertyCodec<GridCell?>(
                static cell => cell is { } c
                    ? (c.IsValid ? new JsonObject { ["row"] = c.Row, ["column"] = c.Column }
                        : throw new JsonException("Invalid grid cell."))
                    : null,
                static node => {
                    if (node is null)
                        return null;
                    if (node is not JsonObject obj ||
                        obj["row"] is not JsonValue jr || !jr.TryGetValue<int>(out var row) ||
                        obj["column"] is not JsonValue jc || !jc.TryGetValue<int>(out var col))
                        throw new JsonException("Expected grid cell { row, column } or null.");
                    var cell = new GridCell(row, col);
                    return cell.IsValid ? cell : throw new JsonException("Invalid grid cell.");
                }),
            validator: static cell => cell is null || cell.Value.IsValid),
        null,
        showInInspector: false);

    // Null follows sibling order; pin both coordinates atomically.
    [ObservableProperty] public partial GridCell? Cell { get; set; }
}
