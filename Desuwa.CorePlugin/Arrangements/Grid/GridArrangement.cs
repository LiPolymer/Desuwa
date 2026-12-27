using System.Text.Json;
using System.Text.Json.Nodes;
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

    static readonly PropertyType<GridColumnSizing> ColumnSizingType = Properties.Enum(
        (GridColumnSizing.UniformAuto, "自适应子项"),
        (GridColumnSizing.EqualStretch, "等分容器宽度"));

    [ModelProperty("自动列数", Min = 1, Max = MaxColumns)]
    public partial int Columns { get; set; } = 4;

    [ModelProperty("列宽模式", Type = nameof(ColumnSizingType))]
    public partial GridColumnSizing ColumnSizing { get; set; } = GridColumnSizing.UniformAuto;

    [ModelProperty("列距", PropertyKind.Length, Min = 0, Max = Layouts.MaxSpacing, Unit = "DIP", Drivable = true)]
    public partial double ColumnSpacing { get; set; } = 8;

    [ModelProperty("行距", PropertyKind.Length, Min = 0, Max = Layouts.MaxSpacing, Unit = "DIP", Drivable = true)]
    public partial double RowSpacing { get; set; } = 8;

    partial void OnColumnSizingChanged(GridColumnSizing value) => OnPropertyChanged(nameof(ScrollAxes));

    public override ScrollAxes ScrollAxes =>
        ColumnSizing == GridColumnSizing.EqualStretch ? ScrollAxes.Vertical : ScrollAxes.Both;
}

public readonly record struct GridCell(int Row, int Column) {
    internal bool IsValid => Row is >= 0 and < GridArrangement.MaxRows &&
        Column is >= 0 and < GridArrangement.MaxColumns;
}

public sealed partial class GridPlacement : Placement {
    static readonly PropertyType<GridCell?> CellType = Properties.Custom(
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
        validator: static cell => cell is null || cell.Value.IsValid);

    // Null follows sibling order; pin both coordinates atomically.
    [ModelProperty("单元格", Type = nameof(CellType), ShowInInspector = false)]
    public partial GridCell? Cell { get; set; }
}
