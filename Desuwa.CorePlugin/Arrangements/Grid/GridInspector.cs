using Desuwa.Framework.Editing;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;

namespace Desuwa.CorePlugin.Arrangements.Grid;

internal sealed class GridInspector : LayoutInspector<GridArrangement> {
    static readonly GridColumnSizing[] SizingModes = [
        GridColumnSizing.UniformAuto, GridColumnSizing.EqualStretch
    ];

    readonly ScrubNumber _columns, _columnSpacing, _rowSpacing;
    readonly ComboBox _sizing = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "自适应子项", "等分容器宽度" }
    };

    public GridInspector() {
        _columns = Integer("自动列数", GridArrangement.MaxColumns, static (layout, value) => layout.Columns = value);
        _columnSpacing = SpacingField("列距（DIP）", static (layout, value) => layout.ColumnSpacing = value);
        _rowSpacing = SpacingField("行距（DIP）", static (layout, value) => layout.RowSpacing = value);
        AutomationProperties.SetName(_sizing, "列宽模式");
        _sizing.SelectionChanged += (_, _) => {
            if (Editing is { } target && _sizing.SelectedIndex >= 0)
                target.ColumnSizing = SizingModes[_sizing.SelectedIndex];
        };
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                InspectorFieldPair.Create(_columns, _sizing, secondLabel: "列宽模式"),
                InspectorFieldPair.Create(
                    new DriverField(GridArrangement.ColumnSpacingField.Id, _columnSpacing),
                    new DriverField(GridArrangement.RowSpacingField.Id, _rowSpacing))
            }
        };
    }

    protected override void ShowValues(GridArrangement target) {
        _columns.Value = target.Columns;
        _sizing.SelectedIndex = Array.IndexOf(SizingModes, target.ColumnSizing);
        _columnSpacing.Value = target.ColumnSpacing;
        _rowSpacing.Value = target.RowSpacing;
    }
}

internal sealed class GridPlacementInspector : LayoutInspector<GridPlacement> {
    readonly ScrubNumber _row, _column;
    readonly Button _reset = new() { Content = "恢复自动排列" };
    readonly TextBlock _hint = new() { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
    GridPanel.Slot? _slot;
    string? _problem;

    public GridPlacementInspector() {
        _row = Integer("行", GridArrangement.MaxRows, (target, value) => Move(target, row: value - 1));
        _column = Integer("列", GridArrangement.MaxColumns, (target, value) => Move(target, column: value - 1));
        _reset.Click += (_, _) => {
            if (Editing is not { } target || Context.IsPreviewing)
                return;
            _problem = null;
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
        _hint.Text = _problem ?? (target.Cell == null
            ? "自动排列 · 拖动或修改行列可固定位置" : "已固定位置 · 方向键可移动一格");
        _problem = null;
    }

    void Move(GridPlacement target, int? row = null, int? column = null) {
        if (Context.IsPreviewing || Context.SelectedHosts[0].Parent is not GridPanel panel)
            return;
        panel.UpdateLayout();
        var current = target.Cell ?? panel[Context.SelectedHosts[0]].Position;
        var cell = new GridCell(row ?? current.Row, column ?? current.Column);
        if (cell.Column >= panel.ColumnLimit)
            _problem = $"等分宽度下最多 {panel.ColumnLimit} 列，请先增加容器的自动列数";
        else if (!panel.CanPlace(cell, Context.SelectedHosts))
            _problem = "该单元格已有固定项目，请选择其他位置";
        else if (cell != current)
            target.Cell = cell;
        // A rejected edit raises no model notification to restore the field.
        if (_problem != null)
            Refresh();
    }
}
