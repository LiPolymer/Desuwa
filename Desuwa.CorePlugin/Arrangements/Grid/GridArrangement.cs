using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;

namespace Desuwa.CorePlugin.Arrangements.Grid;

public enum GridColumnSizing {
    UniformAuto,
    EqualStretch
}

public sealed partial class GridArrangement : Arrangement<GridPlacement> {
    internal const int MaxColumns = 64;
    internal const int MaxRows = 1_000_000;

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
    // Null follows sibling order; pin both coordinates atomically.
    [ObservableProperty] public partial GridCell? Cell { get; set; }
}
