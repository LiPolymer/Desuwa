using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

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

internal sealed class PlacementFields : StackPanel {
    static readonly HorizontalPin[] HorizontalPins = [
        HorizontalPin.Left, HorizontalPin.Center, HorizontalPin.Right, HorizontalPin.Stretch
    ];
    static readonly VerticalPin[] VerticalPins = [
        VerticalPin.Top, VerticalPin.Center, VerticalPin.Bottom, VerticalPin.Stretch
    ];
    static readonly SegmentedOption[] HorizontalOptions = [
        new("靠左", AlignmentIcons.HorizontalLeft),
        new("水平居中", AlignmentIcons.HorizontalCenter),
        new("靠右", AlignmentIcons.HorizontalRight),
        new("水平拉伸", AlignmentIcons.HorizontalStretch)
    ];
    static readonly SegmentedOption[] VerticalOptions = [
        new("靠上", AlignmentIcons.VerticalTop),
        new("竖直居中", AlignmentIcons.VerticalCenter),
        new("靠下", AlignmentIcons.VerticalBottom),
        new("竖直拉伸", AlignmentIcons.VerticalStretch)
    ];

    readonly bool _multi;
    readonly TextBox? _multiX, _multiY;

    readonly AutoDimensionField? _widthField, _heightField;
    readonly CheckBox? _autoAlignCheck;
    readonly SegmentedChoice? _hChoice, _vChoice;
    readonly FANumberBox? _hDistance, _vDistance;

    double _shownH = double.NaN, _shownV = double.NaN;
    InspectorContext? _context;
    FreePlacement? _first;
    IReadOnlyList<FreePlacement>? _group;
    bool _refreshing;

    public PlacementFields(bool multi) {
        _multi = multi;
        Spacing = 10;

        if (multi) {
            var grid = new Avalonia.Controls.Grid {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto"),
                ColumnSpacing = 8
            };
            _multiX = AddMultiField(grid, 0, "ΔX");
            _multiY = AddMultiField(grid, 2, "ΔY");
            var unit = new TextBlock { Text = "DIP", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            Avalonia.Controls.Grid.SetColumn(unit, 4);
            grid.Children.Add(unit);
            Children.Add(grid);
            return;
        }

        _widthField = new AutoDimensionField("宽度", FreePlacement.MinDimension, FreePlacement.MaxDimension);
        _widthField.ValueCommitted += value => {
            if (!_refreshing && CanEdit && _first is { } first && first.HorizontalPin != HorizontalPin.Stretch)
                first.Width = value;
        };

        _heightField = new AutoDimensionField("高度", FreePlacement.MinDimension, FreePlacement.MaxDimension);
        _heightField.ValueCommitted += value => {
            if (!_refreshing && CanEdit && _first is { } first && first.VerticalPin != VerticalPin.Stretch)
                first.Height = value;
        };

        _autoAlignCheck = new CheckBox {
            Content = "自动调整对齐",
            IsChecked = FreePlacementGizmo.AutoAdjustAlignmentOnDrag
        };
        ToolTip.SetTip(_autoAlignCheck, "拖动元素后自动吸附到更贴近的边缘锚点");
        _autoAlignCheck.IsCheckedChanged += (_, _) => {
            if (!_refreshing)
                FreePlacementGizmo.AutoAdjustAlignmentOnDrag = _autoAlignCheck.IsChecked == true;
        };

        _hChoice = new SegmentedChoice(HorizontalOptions);
        _hChoice.SelectionChanged += idx => {
            if (!_refreshing && idx >= 0 && idx < HorizontalPins.Length)
                OnPinChanged(horizontal: true, idx);
        };

        _vChoice = new SegmentedChoice(VerticalOptions);
        _vChoice.SelectionChanged += idx => {
            if (!_refreshing && idx >= 0 && idx < VerticalPins.Length)
                OnPinChanged(horizontal: false, idx);
        };

        _hDistance = CreateDistanceBox("水平距离（DIP）", horizontal: true);
        _vDistance = CreateDistanceBox("垂直距离（DIP）", horizontal: false);

        Children.Add(_widthField);
        Children.Add(_heightField);
        Children.Add(_autoAlignCheck);
        Children.Add(LabeledRow("水平对齐", _hChoice));
        Children.Add(LabeledRow("竖直对齐", _vChoice));
        Children.Add(LabeledRow("水平距离", _hDistance));
        Children.Add(LabeledRow("垂直距离", _vDistance));
    }

    bool CanEdit => _context != null && !_context.IsPreviewing && !_context.Lifetime.IsCancellationRequested;

    static Avalonia.Controls.Grid LabeledRow(string label, Control content) {
        var row = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("56,*"),
            ColumnSpacing = 10
        };
        var caption = new TextBlock {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        };
        Avalonia.Controls.Grid.SetColumn(content, 1);
        row.Children.Add(caption);
        row.Children.Add(content);
        return row;
    }

    FANumberBox CreateDistanceBox(string accessibleName, bool horizontal) {
        var box = new FANumberBox {
            Minimum = -FreePlacement.MaxDimension,
            Maximum = FreePlacement.MaxDimension,
            SmallChange = 1,
            LargeChange = 10,
            SimpleNumberFormat = "0.##",
            SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(box, accessibleName);
        box.ValueChanged += (_, e) => {
            if (_refreshing || !CanEdit || !double.IsFinite(e.NewValue))
                return;
            double shown = horizontal ? _shownH : _shownV;
            if (!double.IsNaN(shown) && Math.Abs(e.NewValue - shown) < 1e-6)
                return;
            if (horizontal)
                _shownH = e.NewValue;
            else
                _shownV = e.NewValue;
            CommitDistance(horizontal, e.NewValue);
        };
        return box;
    }

    TextBox AddMultiField(Avalonia.Controls.Grid grid, int column, string label) {
        var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var field = new TextBox();
        Avalonia.Controls.Grid.SetColumn(caption, column);
        Avalonia.Controls.Grid.SetColumn(field, column + 1);
        AutomationProperties.SetName(field, $"{label}（DIP）");
        field.KeyDown += OnMultiKeyDown;
        field.LostFocus += OnMultiLostFocus;
        grid.Children.Add(caption);
        grid.Children.Add(field);
        return field;
    }

    public void Mount(InspectorContext context, FreePlacement first, IReadOnlyList<FreePlacement>? group = null) {
        _context = context;
        _first = first;
        _group = group;
        if (group is null) {
            first.PropertyChanged += OnPlacementChanged;
            FreePlacementGizmo.AutoAdjustAlignmentChanged += OnAutoAdjustChanged;
        }
        context.PreviewChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        if (_first is not null && _group is null) {
            _first.PropertyChanged -= OnPlacementChanged;
            FreePlacementGizmo.AutoAdjustAlignmentChanged -= OnAutoAdjustChanged;
        }
        if (_context is not null)
            _context.PreviewChanged -= Refresh;
        _first = null;
        _group = null;
        _context = null;
    }

    void OnPlacementChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    void OnAutoAdjustChanged() {
        if (_autoAlignCheck == null)
            return;
        _refreshing = true;
        try {
            _autoAlignCheck.IsChecked = FreePlacementGizmo.AutoAdjustAlignmentOnDrag;
        } finally {
            _refreshing = false;
        }
    }

    void OnPinChanged(bool horizontal, int index) {
        if (!CanEdit || _first is not { } first)
            return;

        var containerSize = ResolveContainerSize();
        var host = _context!.SelectedHosts.Count > 0 ? _context.SelectedHosts[0] : null;
        var current = first.ResolveRect(containerSize, host?.Bounds.Size ?? default);

        if (horizontal) {
            var next = HorizontalPins[index];
            switch (next) {
                case HorizontalPin.Center:
                    if (first.HorizontalPin == HorizontalPin.Stretch)
                        first.Width = Math.Clamp(current.Width, FreePlacement.MinDimension, FreePlacement.MaxDimension);
                    first.HorizontalPin = HorizontalPin.Center;
                    first.OffsetX = 0;
                    break;
                case HorizontalPin.Stretch:
                    first.HorizontalPin = HorizontalPin.Stretch;
                    first.Left = 0;
                    first.Right = 0;
                    first.Width = null;
                    break;
                default:
                    first.ConvertHorizontalPin(next, containerSize.Width, current.X, current.Width);
                    break;
            }
        } else {
            var next = VerticalPins[index];
            switch (next) {
                case VerticalPin.Center:
                    if (first.VerticalPin == VerticalPin.Stretch)
                        first.Height = Math.Clamp(current.Height, FreePlacement.MinDimension, FreePlacement.MaxDimension);
                    first.VerticalPin = VerticalPin.Center;
                    first.OffsetY = 0;
                    break;
                case VerticalPin.Stretch:
                    first.VerticalPin = VerticalPin.Stretch;
                    first.Top = 0;
                    first.Bottom = 0;
                    first.Height = null;
                    break;
                default:
                    first.ConvertVerticalPin(next, containerSize.Height, current.Y, current.Height);
                    break;
            }
        }

        Refresh();
    }

    void Refresh() {
        if (_context == null || _first is not { } first)
            return;
        _refreshing = true;
        try {
            bool readOnly = _context.IsPreviewing;
            if (_multi) {
                _multiX!.IsReadOnly = readOnly;
                _multiY!.IsReadOnly = readOnly;
                if (readOnly && _context.SelectedHosts.Count > 0 &&
                    _context.SelectedHosts[0].Parent is FreeCanvas canvas &&
                    canvas.TryGetPreview(_context.SelectedHosts[0], out var preview)) {
                    var current = first.ResolveRect(canvas.Bounds.Size, _context.SelectedHosts[0].Bounds.Size);
                    _multiX.Text = (preview.X - current.X).ToString("0.##", CultureInfo.CurrentCulture);
                    _multiY.Text = (preview.Y - current.Y).ToString("0.##", CultureInfo.CurrentCulture);
                } else {
                    _multiX.Text = "0";
                    _multiY.Text = "0";
                }
                return;
            }

            var host = _context.SelectedHosts.Count > 0 ? _context.SelectedHosts[0] : null;
            double measuredW = host?.Bounds.Width > 0 ? host.Bounds.Width : (first.Width ?? FreePlacement.MinDimension);
            double measuredH = host?.Bounds.Height > 0 ? host.Bounds.Height : (first.Height ?? FreePlacement.MinDimension);
            if (readOnly && host?.Parent is FreeCanvas previewCanvas && previewCanvas.TryGetPreview(host, out var previewRect)) {
                measuredW = previewRect.Width;
                measuredH = previewRect.Height;
            }

            _widthField!.Update(first.Width, measuredW, first.HorizontalPin == HorizontalPin.Stretch, readOnly);
            _heightField!.Update(first.Height, measuredH, first.VerticalPin == VerticalPin.Stretch, readOnly);

            _autoAlignCheck!.IsChecked = FreePlacementGizmo.AutoAdjustAlignmentOnDrag;

            _hChoice!.IsEnabled = !readOnly;
            _vChoice!.IsEnabled = !readOnly;
            _hChoice.SelectedIndex = Array.IndexOf(HorizontalPins, first.HorizontalPin);
            _vChoice.SelectedIndex = Array.IndexOf(VerticalPins, first.VerticalPin);

            UpdateDistances(first, host, readOnly);
        } finally {
            _refreshing = false;
        }
    }

    void UpdateDistances(FreePlacement first, Framework.Runtime.ElementHost? host, bool readOnly) {
        bool hEditable = !readOnly && first.HorizontalPin is HorizontalPin.Left or HorizontalPin.Right;
        bool vEditable = !readOnly && first.VerticalPin is VerticalPin.Top or VerticalPin.Bottom;
        _hDistance!.IsEnabled = hEditable;
        _vDistance!.IsEnabled = vEditable;

        double hVal, vVal;
        if (readOnly && host?.Parent is FreeCanvas canvas && canvas.TryGetPreview(host, out var rect)) {
            var size = canvas.Bounds.Size;
            hVal = first.HorizontalPin switch {
                HorizontalPin.Right => size.Width - rect.Right,
                HorizontalPin.Center => (rect.Left + rect.Width / 2) - size.Width / 2,
                _ => rect.Left
            };
            vVal = first.VerticalPin switch {
                VerticalPin.Bottom => size.Height - rect.Bottom,
                VerticalPin.Center => (rect.Top + rect.Height / 2) - size.Height / 2,
                _ => rect.Top
            };
        } else {
            hVal = first.HorizontalPin switch {
                HorizontalPin.Right => first.Right,
                HorizontalPin.Center => first.OffsetX,
                _ => first.Left
            };
            vVal = first.VerticalPin switch {
                VerticalPin.Bottom => first.Bottom,
                VerticalPin.Center => first.OffsetY,
                _ => first.Top
            };
        }

        double roundedH = double.IsFinite(hVal) ? Math.Round(hVal, 2) : 0;
        double roundedV = double.IsFinite(vVal) ? Math.Round(vVal, 2) : 0;
        _shownH = roundedH;
        _shownV = roundedV;
        _hDistance.Value = roundedH;
        _vDistance.Value = roundedV;
    }

    void CommitDistance(bool horizontal, double value) {
        if (_first is not { } first)
            return;
        if (horizontal && first.HorizontalPin is not (HorizontalPin.Left or HorizontalPin.Right))
            return;
        if (!horizontal && first.VerticalPin is not (VerticalPin.Top or VerticalPin.Bottom))
            return;

        MoveSingle(horizontal, value);
        Refresh();
    }

    void MoveSingle(bool horizontal, double value) {
        var first = _first!;
        var current = horizontal
            ? (first.HorizontalPin == HorizontalPin.Right ? first.Right : first.Left)
            : (first.VerticalPin == VerticalPin.Bottom ? first.Bottom : first.Top);

        double distance = horizontal
            ? (first.HorizontalPin == HorizontalPin.Right ? current - value : value - current)
            : (first.VerticalPin == VerticalPin.Bottom ? current - value : value - current);
        if (distance == 0)
            return;

        var offset = horizontal ? new Vector(distance, 0) : new Vector(0, distance);
        var hosts = _context!.SelectedHosts;
        Vector delta = offset;
        if (hosts.Count > 0 && _context.OverlaySize.Width > 0 && _context.OverlaySize.Height > 0 &&
            _context.ParentToOverlay.TryInvert(out _)) {
            var limits = MovementLimits.For(hosts[0], _context.OverlaySize, _context.ParentToOverlay);
            limits.Include(hosts[0], first);
            delta = limits.ConstrainParent(offset);
        }

        if ((horizontal && delta.X == distance) || (!horizontal && delta.Y == distance)) {
            if (horizontal) {
                if (first.HorizontalPin == HorizontalPin.Right)
                    first.Right = value;
                else
                    first.Left = value;
            } else {
                if (first.VerticalPin == VerticalPin.Bottom)
                    first.Bottom = value;
                else
                    first.Top = value;
            }
        } else {
            first.ApplyDelta(delta);
        }
    }

    void OnMultiKeyDown(object? sender, KeyEventArgs e) {
        if (_context == null || sender is not TextBox field || e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        if (e.Key == Key.Enter)
            CommitMulti(field);
        else
            Refresh();
        field.SelectAll();
    }

    void OnMultiLostFocus(object? sender, RoutedEventArgs e) => CommitMulti((TextBox)sender!);

    void CommitMulti(TextBox field) {
        if (_refreshing || !CanEdit || !_multi)
            return;
        if (double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
            double.IsFinite(value))
            MoveMulti(field == _multiX, value);
        Refresh();
    }

    void MoveMulti(bool horizontal, double value) {
        if (value == 0 || _group == null)
            return;
        var offset = horizontal ? new Vector(value, 0) : new Vector(0, value);
        var hosts = _context!.SelectedHosts;
        Vector delta = offset;
        if (hosts.Count > 0 && _context.OverlaySize.Width > 0 && _context.OverlaySize.Height > 0 &&
            _context.ParentToOverlay.TryInvert(out _)) {
            var limits = MovementLimits.For(hosts[0], _context.OverlaySize, _context.ParentToOverlay);
            int movable = 0;
            for (int i = 0; i < _group.Count && i < hosts.Count; i++) {
                if (_group[i].IsFill)
                    continue;
                limits.Include(hosts[i], _group[i]);
                movable++;
            }
            if (movable == 0)
                return;
            delta = limits.ConstrainParent(offset);
        }
        foreach (var placement in _group) {
            if (!placement.IsFill)
                placement.ApplyDelta(delta);
        }
    }

    Size ResolveContainerSize() {
        if (_context!.SelectedHosts.Count > 0 && _context.SelectedHosts[0].GetVisualParent() is { } parent) {
            if (parent is FreeCanvas canvas) {
                var viewport = canvas.ResolveViewportSize(canvas.Bounds.Size);
                if (!double.IsInfinity(viewport.Width) && !double.IsInfinity(viewport.Height) &&
                    viewport.Width > 0 && viewport.Height > 0)
                    return viewport;
            }
            if (parent.Bounds.Width > 0 && parent.Bounds.Height > 0)
                return parent.Bounds.Size;
        }
        if (_context.OverlaySize.Width > 0 && _context.OverlaySize.Height > 0 &&
            _context.ParentToOverlay.TryInvert(out var inverse)) {
            var origin = default(Point).Transform(inverse);
            var corner = new Point(_context.OverlaySize.Width, _context.OverlaySize.Height).Transform(inverse);
            return new Size(Math.Abs(corner.X - origin.X), Math.Abs(corner.Y - origin.Y));
        }
        return new Size(448, 320);
    }
}
