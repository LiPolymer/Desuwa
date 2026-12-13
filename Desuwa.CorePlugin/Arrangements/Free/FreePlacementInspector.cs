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
    readonly Avalonia.Controls.Grid? _marginGrid;
    readonly FANumberBox? _hBox1, _hBox2, _vBox1, _vBox2;
    readonly TextBlock? _hint;

    double _shownH1 = double.NaN, _shownH2 = double.NaN, _shownV1 = double.NaN, _shownV2 = double.NaN;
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
        ToolTip.SetTip(_autoAlignCheck, "拖动元素后自动吸附到更贴近的边缘或中心锚点");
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

        _hBox1 = CreateMarginBox(v => CommitHorizontal1(v));
        _hBox2 = CreateMarginBox(v => CommitHorizontal2(v));
        _vBox1 = CreateMarginBox(v => CommitVertical1(v));
        _vBox2 = CreateMarginBox(v => CommitVertical2(v));

        _marginGrid = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 10,
            RowSpacing = 8,
            Children = { _hBox1, _hBox2, _vBox1, _vBox2 }
        };

        var footer = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        _hint = new TextBlock {
            Text = "边距与偏移单位为 DIP。",
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        var fill = new Button {
            Content = "铺满父容器",
            FontSize = 12,
            Padding = new Thickness(10, 4)
        };
        fill.Click += (_, _) => FillCanvas();
        Avalonia.Controls.Grid.SetColumn(fill, 1);
        footer.Children.Add(_hint);
        footer.Children.Add(fill);

        Children.Add(_widthField);
        Children.Add(_heightField);
        Children.Add(_autoAlignCheck);
        Children.Add(LabeledRow("水平对齐", _hChoice));
        Children.Add(LabeledRow("竖直对齐", _vChoice));
        Children.Add(_marginGrid);
        Children.Add(footer);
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

    FANumberBox CreateMarginBox(Action<double> commit) {
        var box = new FANumberBox {
            Minimum = -FreePlacement.MaxDimension,
            Maximum = FreePlacement.MaxDimension,
            SmallChange = 1,
            LargeChange = 10,
            SimpleNumberFormat = "0.##",
            SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        box.ValueChanged += (_, e) => {
            if (_refreshing || !CanEdit || !double.IsFinite(e.NewValue))
                return;
            double shown = GetShownValue(box);
            if (!double.IsNaN(shown) && Math.Abs(e.NewValue - shown) < 1e-6)
                return;
            SetShownValue(box, e.NewValue);
            commit(e.NewValue);
        };
        return box;
    }

    double GetShownValue(FANumberBox box) =>
        box == _hBox1 ? _shownH1 : box == _hBox2 ? _shownH2 : box == _vBox1 ? _shownV1 : _shownV2;

    void SetShownValue(FANumberBox box, double value) {
        if (box == _hBox1) _shownH1 = value;
        else if (box == _hBox2) _shownH2 = value;
        else if (box == _vBox1) _shownV1 = value;
        else if (box == _vBox2) _shownV2 = value;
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

        if (horizontal)
            first.ConvertHorizontalPin(HorizontalPins[index], containerSize.Width, current.X, current.Width);
        else
            first.ConvertVerticalPin(VerticalPins[index], containerSize.Height, current.Y, current.Height);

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

            UpdateMargins(first, host, readOnly);

            if (_hint != null) {
                _hint.Text = first.IsFill
                    ? "已铺满父容器，四边边距决定留白，画布手柄已隐藏防误触。"
                    : "边距与偏移单位为 DIP；取消勾选自动后可固定宽高。";
            }
        } finally {
            _refreshing = false;
        }
    }

    void UpdateMargins(FreePlacement first, Framework.Runtime.ElementHost? host, bool readOnly) {
        bool hStretch = first.HorizontalPin == HorizontalPin.Stretch;
        bool vStretch = first.VerticalPin == VerticalPin.Stretch;

        _hBox1!.IsEnabled = !readOnly;
        _hBox2!.IsEnabled = !readOnly;
        _vBox1!.IsEnabled = !readOnly;
        _vBox2!.IsEnabled = !readOnly;

        string h1Label = first.HorizontalPin switch {
            HorizontalPin.Right => "右边距（DIP）",
            HorizontalPin.Center => "水平偏移（DIP）",
            _ => "左边距（DIP）"
        };
        string v1Label = first.VerticalPin switch {
            VerticalPin.Bottom => "下边距（DIP）",
            VerticalPin.Center => "竖直偏移（DIP）",
            _ => "上边距（DIP）"
        };

        SetMarginHeader(_hBox1, h1Label);
        SetMarginHeader(_hBox2, "右边距（DIP）");
        SetMarginHeader(_vBox1, v1Label);
        SetMarginHeader(_vBox2, "下边距（DIP）");

        _hBox2.IsVisible = hStretch;
        _vBox2.IsVisible = vStretch;

        if (!hStretch && !vStretch) {
            Place(_hBox1, 0, 0);
            Place(_vBox1, 0, 1);
        } else if (hStretch && !vStretch) {
            Place(_hBox1, 0, 0);
            Place(_hBox2, 0, 1);
            Place(_vBox1, 1, 0);
        } else if (!hStretch && vStretch) {
            Place(_hBox1, 0, 0);
            Place(_vBox1, 1, 0);
            Place(_vBox2, 1, 1);
        } else {
            Place(_hBox1, 0, 0);
            Place(_hBox2, 0, 1);
            Place(_vBox1, 1, 0);
            Place(_vBox2, 1, 1);
        }

        if (readOnly && host?.Parent is FreeCanvas canvas && canvas.TryGetPreview(host, out var rect)) {
            var size = canvas.Bounds.Size;
            SetBoxValue(_hBox1, first.HorizontalPin switch {
                HorizontalPin.Left or HorizontalPin.Stretch => rect.Left,
                HorizontalPin.Right => size.Width - rect.Right,
                HorizontalPin.Center => (rect.Left + rect.Width / 2) - size.Width / 2,
                _ => rect.Left
            });
            SetBoxValue(_hBox2, size.Width - rect.Right);
            SetBoxValue(_vBox1, first.VerticalPin switch {
                VerticalPin.Top or VerticalPin.Stretch => rect.Top,
                VerticalPin.Bottom => size.Height - rect.Bottom,
                VerticalPin.Center => (rect.Top + rect.Height / 2) - size.Height / 2,
                _ => rect.Top
            });
            SetBoxValue(_vBox2, size.Height - rect.Bottom);
            return;
        }

        SetBoxValue(_hBox1, first.HorizontalPin switch {
            HorizontalPin.Right => first.Right,
            HorizontalPin.Center => first.OffsetX,
            _ => first.Left
        });
        SetBoxValue(_hBox2, first.Right);
        SetBoxValue(_vBox1, first.VerticalPin switch {
            VerticalPin.Bottom => first.Bottom,
            VerticalPin.Center => first.OffsetY,
            _ => first.Top
        });
        SetBoxValue(_vBox2, first.Bottom);
    }

    static void SetMarginHeader(FANumberBox box, string header) {
        box.Header = header;
        AutomationProperties.SetName(box, header);
    }

    static void Place(Control control, int row, int column) {
        Avalonia.Controls.Grid.SetRow(control, row);
        Avalonia.Controls.Grid.SetColumn(control, column);
    }

    void SetBoxValue(FANumberBox box, double modelValue) {
        double rounded = double.IsFinite(modelValue) ? Math.Round(modelValue, 2) : 0;
        SetShownValue(box, rounded);
        box.Value = rounded;
    }

    void CommitHorizontal1(double value) {
        if (_first is not { } first)
            return;
        if (first.HorizontalPin == HorizontalPin.Stretch)
            first.Left = value;
        else
            MoveSingle(horizontal: true, value);
    }

    void CommitHorizontal2(double value) {
        if (_first is { HorizontalPin: HorizontalPin.Stretch } first)
            first.Right = value;
    }

    void CommitVertical1(double value) {
        if (_first is not { } first)
            return;
        if (first.VerticalPin == VerticalPin.Stretch)
            first.Top = value;
        else
            MoveSingle(horizontal: false, value);
    }

    void CommitVertical2(double value) {
        if (_first is { VerticalPin: VerticalPin.Stretch } first)
            first.Bottom = value;
    }

    void MoveSingle(bool horizontal, double value) {
        var first = _first!;
        var current = horizontal
            ? first.HorizontalPin switch {
                HorizontalPin.Right => first.Right,
                HorizontalPin.Center => first.OffsetX,
                _ => first.Left
            }
            : first.VerticalPin switch {
                VerticalPin.Bottom => first.Bottom,
                VerticalPin.Center => first.OffsetY,
                _ => first.Top
            };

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
                switch (first.HorizontalPin) {
                    case HorizontalPin.Left: first.Left = value; break;
                    case HorizontalPin.Right: first.Right = value; break;
                    case HorizontalPin.Center: first.OffsetX = value; break;
                }
            } else {
                switch (first.VerticalPin) {
                    case VerticalPin.Top: first.Top = value; break;
                    case VerticalPin.Bottom: first.Bottom = value; break;
                    case VerticalPin.Center: first.OffsetY = value; break;
                }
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

    void FillCanvas() {
        if (!CanEdit || _first is not { } first)
            return;
        first.SetFill(0);
        Refresh();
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
