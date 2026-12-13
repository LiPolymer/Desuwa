using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Arrangements.Grid;

internal sealed class GridInspector : LayoutInspector<GridArrangement> {
    readonly FANumberBox _columns, _spacing;

    public GridInspector() {
        _columns = Integer("自动列数", GridArrangement.MaxColumns, static (layout, value) => layout.Columns = value);
        _spacing = SpacingField(static (layout, value) => layout.Spacing = value);
        Content = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = { _columns, _spacing }
        };
    }

    protected override void ShowValues(GridArrangement target) {
        _columns.Value = target.Columns;
        _spacing.Value = target.Spacing;
    }
}

internal sealed class GridPlacementInspector : LayoutInspector<GridPlacement> {
    readonly FANumberBox _row, _column;
    readonly Button _reset = new() { Content = "恢复自动排列" };
    readonly TextBlock _hint = new() { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
    GridPanel.Slot? _slot;
    bool _occupied;

    public GridPlacementInspector() {
        _row = Integer("行", GridArrangement.MaxRows, (target, value) => Move(target, row: value - 1));
        _column = Integer("列", GridArrangement.MaxColumns, (target, value) => Move(target, column: value - 1));
        _reset.Click += (_, _) => {
            if (Editing is not { } target || Context.IsPreviewing)
                return;
            _occupied = false;
            target.Cell = null;
        };
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _row, _column } },
                _hint, _reset
            }
        };
    }

    protected override void Attach() => Context.PreviewChanged += Refresh;

    protected override void Detach() {
        Context.PreviewChanged -= Refresh;
        if (_slot != null)
            _slot.PositionChanged -= Refresh;
        _slot = null;
    }

    protected override void ShowValues(GridPlacement target) {
        var host = Context.SelectedHosts[0];
        var slot = host.Parent is GridPanel panel ? panel[host] : null;
        if (_slot != slot) {
            if (_slot != null)
                _slot.PositionChanged -= Refresh;
            _slot = slot;
            if (slot != null)
                slot.PositionChanged += Refresh;
        }
        var cell = slot?.Preview ?? target.Cell ?? slot?.Position ?? default;
        _row.Value = cell.Row + 1;
        _column.Value = cell.Column + 1;
        _row.IsEnabled = _column.IsEnabled = !Context.IsPreviewing;
        _reset.IsVisible = target.Cell != null;
        _reset.IsEnabled = !Context.IsPreviewing;
        _hint.Text = _occupied ? "该单元格已有固定项目，请选择其他位置" :
            target.Cell == null ? "自动排列 · 拖动或修改行列可固定位置" : "已固定位置 · 方向键可移动一格";
        _occupied = false;
    }

    void Move(GridPlacement target, int? row = null, int? column = null) {
        if (Context.IsPreviewing || Context.SelectedHosts[0].Parent is not GridPanel panel)
            return;
        panel.UpdateLayout();
        var current = target.Cell ?? panel[Context.SelectedHosts[0]].Position;
        var cell = new GridCell(row ?? current.Row, column ?? current.Column);
        _occupied = !panel.CanPlace(cell, Context.SelectedHosts);
        if (!_occupied && cell != current)
            target.Cell = cell;
    }
}
