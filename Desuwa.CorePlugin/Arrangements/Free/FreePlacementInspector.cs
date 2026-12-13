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
    readonly PositionFields _fields = new("X", "Y");

    public FreePlacementInspector() => Content = _fields;

    public void Mount(FreePlacement target, InspectorContext context) => _fields.Mount(context, target);
    public void Unmount() => _fields.Unmount();
}

public sealed class FreePlacementMultiInspector : UserControl, IInspector<IReadOnlyList<FreePlacement>> {
    readonly PositionFields _fields = new("ΔX", "ΔY");

    public FreePlacementMultiInspector() => Content = _fields;

    public void Mount(IReadOnlyList<FreePlacement> target, InspectorContext context) =>
        _fields.Mount(context, target[0], target);

    public void Unmount() => _fields.Unmount();
}

internal sealed class PositionFields : Avalonia.Controls.Grid {
    readonly TextBox _x = new();
    readonly TextBox _y = new();
    InspectorContext? _context;
    FreePlacement? _first;
    IReadOnlyList<FreePlacement>? _group;

    public PositionFields(string xLabel, string yLabel) {
        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto");
        ColumnSpacing = 8;
        AddField(_x, xLabel, 0);
        AddField(_y, yLabel, 2);
        var unit = new TextBlock { Text = "DIP", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        SetColumn(unit, 4);
        Children.Add(unit);
    }

    void AddField(TextBox field, string label, int column) {
        var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        SetColumn(caption, column);
        SetColumn(field, column + 1);
        AutomationProperties.SetName(field, $"{label}（DIP）");
        Children.Add(caption);
        Children.Add(field);
    }

    public void Mount(InspectorContext context, FreePlacement first, IReadOnlyList<FreePlacement>? group = null) {
        _context = context;
        _first = first;
        _group = group;
        if (group is null)
            first.PropertyChanged += OnPositionChanged;
        context.PreviewChanged += Refresh;
        _x.KeyDown += OnKeyDown;
        _y.KeyDown += OnKeyDown;
        _x.LostFocus += OnLostFocus;
        _y.LostFocus += OnLostFocus;
        Refresh();
    }

    public void Unmount() {
        if (_first is not null && _group is null)
            _first.PropertyChanged -= OnPositionChanged;
        if (_context is not null)
            _context.PreviewChanged -= Refresh;
        _x.KeyDown -= OnKeyDown;
        _y.KeyDown -= OnKeyDown;
        _x.LostFocus -= OnLostFocus;
        _y.LostFocus -= OnLostFocus;
        _first = null;
        _group = null;
        _context = null;
    }

    void OnPositionChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(FreePlacement.X))
            RefreshField(_x);
        else if (e.PropertyName == nameof(FreePlacement.Y))
            RefreshField(_y);
    }

    void Refresh() {
        var context = _context!;
        _x.IsReadOnly = _y.IsReadOnly = context.IsPreviewing;
        RefreshField(_x);
        RefreshField(_y);
    }

    void RefreshField(TextBox field) {
        var horizontal = field == _x;
        var host = _context!.SelectedHosts[0];
        var start = _first!.Position;
        var position = horizontal ? start.X : start.Y;
        if (_context!.IsPreviewing) {
            // Every member receives the same translation, so one host gives the group's offset.
            var preview = horizontal ? Canvas.GetLeft(host) : Canvas.GetTop(host);
            field.Text = (_group is null ? preview : preview - position).ToString("0.##", CultureInfo.CurrentCulture);
        } else {
            field.Text = _group is null ? position.ToString(CultureInfo.CurrentCulture) : "0";
        }
    }

    void OnKeyDown(object? sender, KeyEventArgs e) {
        if (sender is not TextBox field || e.Key is not (Key.Enter or Key.Escape))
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
        if (_context!.IsPreviewing || _context.Lifetime.IsCancellationRequested)
            return;
        if (double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && double.IsFinite(value))
            Move(field == _x, value);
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
