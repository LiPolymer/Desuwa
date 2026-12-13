using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreePlacementInspector : UserControl, IInspector<FreePlacement> {
    readonly PlacementFields _fields = new(multi: false);

    public FreePlacementInspector() => Content = _fields;

    public void Mount(FreePlacement target, InspectorContext context) => _fields.Mount(context, target);
    public void Unmount() => _fields.Unmount();
}

public sealed class FreePlacementMultiInspector : UserControl, IInspector<IReadOnlyList<FreePlacement>> {
    readonly PlacementFields _fields = new(multi: true);

    public FreePlacementMultiInspector() => Content = _fields;

    public void Mount(IReadOnlyList<FreePlacement> target, InspectorContext context) =>
        _fields.Mount(context, target[0], target);

    public void Unmount() => _fields.Unmount();
}

internal sealed class PlacementFields : Avalonia.Controls.Grid {
    readonly TextBox _x, _y;
    readonly TextBox? _width, _height;
    InspectorContext? _context;
    FreePlacement? _first;
    IReadOnlyList<FreePlacement>? _group;

    public PlacementFields(bool multi) {
        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto");
        RowDefinitions = new RowDefinitions(multi ? "Auto" : "Auto,Auto,Auto");
        ColumnSpacing = RowSpacing = 8;
        _x = AddField(multi ? "ΔX" : "X", 0, 0);
        _y = AddField(multi ? "ΔY" : "Y", 0, 2);
        var unit = new TextBlock { Text = "DIP", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        SetColumn(unit, 4);
        SetRowSpan(unit, multi ? 1 : 2);
        Children.Add(unit);
        if (!multi) {
            _width = AddField("宽", 1, 0);
            _height = AddField("高", 1, 2);
            _width.PlaceholderText = _height.PlaceholderText = "自动";
            var hint = new TextBlock { Text = "宽、高可分别留空，恢复自动尺寸。", FontSize = 12, Opacity = 0.75 };
            SetRow(hint, 2);
            SetColumnSpan(hint, 5);
            Children.Add(hint);
        }
    }

    TextBox AddField(string label, int row, int column) {
        var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var field = new TextBox();
        SetRow(caption, row);
        SetRow(field, row);
        SetColumn(caption, column);
        SetColumn(field, column + 1);
        AutomationProperties.SetName(field, $"{label}（DIP）");
        field.KeyDown += OnKeyDown;
        field.LostFocus += OnLostFocus;
        Children.Add(caption);
        Children.Add(field);
        return field;
    }

    public void Mount(InspectorContext context, FreePlacement first, IReadOnlyList<FreePlacement>? group = null) {
        _context = context;
        _first = first;
        _group = group;
        if (group is null)
            first.PropertyChanged += OnPositionChanged;
        context.PreviewChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        if (_first is not null && _group is null)
            _first.PropertyChanged -= OnPositionChanged;
        if (_context is not null)
            _context.PreviewChanged -= Refresh;
        _first = null;
        _group = null;
        _context = null;
    }

    void OnPositionChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(FreePlacement.X))
            RefreshField(_x);
        else if (e.PropertyName == nameof(FreePlacement.Y))
            RefreshField(_y);
        else if (e.PropertyName == nameof(FreePlacement.Width))
            RefreshField(_width!);
        else if (e.PropertyName == nameof(FreePlacement.Height))
            RefreshField(_height!);
    }

    void Refresh() {
        RefreshField(_x);
        RefreshField(_y);
        if (_width != null && _height != null) {
            RefreshField(_width);
            RefreshField(_height);
        }
    }

    void RefreshField(TextBox field) {
        var context = _context!;
        field.IsReadOnly = context.IsPreviewing;
        var host = context.SelectedHosts[0];
        var first = _first!;
        if (field == _width || field == _height) {
            double? size = field == _width ? first.Width : first.Height;
            if (context.IsPreviewing) {
                var preview = field == _width ? host.Width : host.Height;
                size = double.IsNaN(preview) ? null : preview;
            }
            field.Text = size?.ToString(context.IsPreviewing ? "0.##" : null, CultureInfo.CurrentCulture);
            return;
        }
        var horizontal = field == _x;
        var position = horizontal ? first.X : first.Y;
        if (context.IsPreviewing) {
            // Every member receives the same translation, so one host gives the group's offset.
            var preview = horizontal ? Canvas.GetLeft(host) : Canvas.GetTop(host);
            field.Text = (_group is null ? preview : preview - position).ToString("0.##", CultureInfo.CurrentCulture);
        } else {
            field.Text = _group is null ? position.ToString(CultureInfo.CurrentCulture) : "0";
        }
    }

    void OnKeyDown(object? sender, KeyEventArgs e) {
        if (_context == null || sender is not TextBox field || e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        if (e.Key == Key.Enter)
            Commit(field);
        else
            RefreshField(field);
        field.SelectAll();
    }

    void OnLostFocus(object? sender, RoutedEventArgs e) => Commit((TextBox)sender!);

    void Commit(TextBox field) {
        if (_context == null || _context.IsPreviewing || _context.Lifetime.IsCancellationRequested)
            return;
        var valid = double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value);
        if (field == _width || field == _height) {
            bool auto = string.IsNullOrWhiteSpace(field.Text);
            if (auto || valid && value is >= FreePlacement.MinDimension and <= FreePlacement.MaxDimension) {
                if (field == _width)
                    _first!.Width = auto ? null : value;
                else
                    _first!.Height = auto ? null : value;
            }
        } else if (valid && double.IsFinite(value)) {
            Move(field == _x, value);
        }
        // Revert invalid input, show the constrained value, or consume a one-shot offset.
        RefreshField(field);
    }

    void Move(bool horizontal, double value) {
        var first = _first!;
        var hosts = _context!.SelectedHosts;
        var start = first.Position;
        var distance = _group is null ? value - (horizontal ? start.X : start.Y) : value;
        if (distance == 0 || !double.IsFinite(distance))
            return;

        var offset = horizontal ? new Vector(distance, 0) : new Vector(0, distance);
        var limits = new MovementLimits(_context.OverlaySize, _context.ParentToOverlay);
        limits.Include(hosts[0], first);
        if (_group is not null) {
            for (int i = 1; i < _group.Count; i++)
                limits.Include(hosts[i], _group[i]);
        }
        var delta = limits.ConstrainParent(offset);
        if (_group is null) {
            // Preserve the typed coordinate exactly when the viewport didn't constrain it.
            first.Position = new Point(
                horizontal && delta.X == distance ? value : start.X + delta.X,
                !horizontal && delta.Y == distance ? value : start.Y + delta.Y);
        } else {
            foreach (var placement in _group)
                placement.Position += delta;
        }
    }
}
