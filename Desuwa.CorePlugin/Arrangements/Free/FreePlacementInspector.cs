using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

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
    static readonly HorizontalPin[] HorizontalPins = [
        HorizontalPin.Left, HorizontalPin.Center, HorizontalPin.Right, HorizontalPin.Stretch
    ];
    static readonly string[] HorizontalPinLabels = ["靠左", "居中", "靠右", "拉伸"];
    static readonly VerticalPin[] VerticalPins = [
        VerticalPin.Top, VerticalPin.Center, VerticalPin.Bottom, VerticalPin.Stretch
    ];
    static readonly string[] VerticalPinLabels = ["靠上", "居中", "靠下", "拉伸"];

    readonly bool _multi;
    readonly ComboBox? _hPin, _vPin;
    readonly TextBlock _hLabel1 = null!, _hLabel2 = null!, _vLabel1 = null!, _vLabel2 = null!;
    readonly TextBox _hField1 = null!, _hField2 = null!, _vField1 = null!, _vField2 = null!;
    readonly TextBlock? _hint;
    InspectorContext? _context;
    FreePlacement? _first;
    IReadOnlyList<FreePlacement>? _group;
    bool _refreshing;

    public PlacementFields(bool multi) {
        _multi = multi;
        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto");
        ColumnSpacing = RowSpacing = 8;

        if (multi) {
            RowDefinitions = new RowDefinitions("Auto");
            _hField1 = AddField(0, 0, "ΔX", out _hLabel1);
            _vField1 = AddField(0, 2, "ΔY", out _vLabel1);
            var unit = new TextBlock { Text = "DIP", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(unit, 4);
            Children.Add(unit);
            return;
        }

        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto");

        _hPin = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = HorizontalPinLabels };
        _vPin = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = VerticalPinLabels };
        AutomationProperties.SetName(_hPin, "水平约束");
        AutomationProperties.SetName(_vPin, "垂直约束");
        _hPin.SelectionChanged += (_, _) => OnPinChanged(horizontal: true);
        _vPin.SelectionChanged += (_, _) => OnPinChanged(horizontal: false);

        var pinRow = new UniformGridLike();
        Children.Add(pinRow.Wrap("水平约束", _hPin, "垂直约束", _vPin));
        SetRow(Children[^1], 0);
        SetColumnSpan(Children[^1], 5);

        _hField1 = AddField(1, 0, "左", out _hLabel1);
        _hField2 = AddField(1, 2, "宽", out _hLabel2);
        _vField1 = AddField(2, 0, "上", out _vLabel1);
        _vField2 = AddField(2, 2, "高", out _vLabel2);

        var dip = new TextBlock { Text = "DIP", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        SetRow(dip, 1);
        SetColumn(dip, 4);
        SetRowSpan(dip, 2);
        Children.Add(dip);

        var footer = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8
        };
        _hint = new TextBlock {
            Text = "宽、高可分别留空，恢复自动尺寸。", FontSize = 12, Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        var fill = new Button {
            Content = "铺满父容器", FontSize = 12, Padding = new Thickness(10, 4)
        };
        fill.Click += (_, _) => FillCanvas();
        SetColumn(fill, 1);
        footer.Children.Add(_hint);
        footer.Children.Add(fill);
        SetRow(footer, 3);
        SetColumnSpan(footer, 5);
        Children.Add(footer);
    }

    sealed class UniformGridLike : Avalonia.Controls.Grid {
        public Avalonia.Controls.Grid Wrap(string l1, Control c1, string l2, Control c2) {
            ColumnDefinitions = new ColumnDefinitions("*,*");
            ColumnSpacing = 10;
            var left = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = l1, FontSize = 12 }, c1 } };
            var right = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = l2, FontSize = 12 }, c2 } };
            SetColumn(right, 1);
            Children.Add(left);
            Children.Add(right);
            return this;
        }
    }

    TextBox AddField(int row, int column, string label, out TextBlock caption) {
        caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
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
            first.PropertyChanged += OnPlacementChanged;
        context.PreviewChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        if (_first is not null && _group is null)
            _first.PropertyChanged -= OnPlacementChanged;
        if (_context is not null)
            _context.PreviewChanged -= Refresh;
        _first = null;
        _group = null;
        _context = null;
    }

    void OnPlacementChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    void OnPinChanged(bool horizontal) {
        if (_refreshing || _context == null || _context.IsPreviewing ||
            _context.Lifetime.IsCancellationRequested || _first is not { } first)
            return;

        var containerSize = ResolveContainerSize();
        var host = _context.SelectedHosts.Count > 0 ? _context.SelectedHosts[0] : null;
        var current = first.ResolveRect(containerSize, host?.Bounds.Size ?? default);

        if (horizontal && _hPin?.SelectedIndex is >= 0 and < 4)
            first.ConvertHorizontalPin(HorizontalPins[_hPin.SelectedIndex], containerSize.Width, current.X, current.Width);
        else if (!horizontal && _vPin?.SelectedIndex is >= 0 and < 4)
            first.ConvertVerticalPin(VerticalPins[_vPin.SelectedIndex], containerSize.Height, current.Y, current.Height);

        Refresh();
    }

    void Refresh() {
        if (_context == null || _first is not { } first)
            return;
        _refreshing = true;
        try {
            bool readOnly = _context.IsPreviewing;
            if (_multi) {
                _hField1.IsReadOnly = readOnly;
                _vField1.IsReadOnly = readOnly;
                if (readOnly && _context.SelectedHosts.Count > 0 &&
                    _context.SelectedHosts[0].Parent is FreeCanvas canvas &&
                    canvas.TryGetPreview(_context.SelectedHosts[0], out var preview)) {
                    var current = first.ResolveRect(canvas.Bounds.Size, _context.SelectedHosts[0].Bounds.Size);
                    _hField1.Text = (preview.X - current.X).ToString("0.##", CultureInfo.CurrentCulture);
                    _vField1.Text = (preview.Y - current.Y).ToString("0.##", CultureInfo.CurrentCulture);
                } else {
                    _hField1.Text = "0";
                    _vField1.Text = "0";
                }
                return;
            }

            _hPin!.IsEnabled = !readOnly;
            _vPin!.IsEnabled = !readOnly;
            _hPin.SelectedIndex = Array.IndexOf(HorizontalPins, first.HorizontalPin);
            _vPin.SelectedIndex = Array.IndexOf(VerticalPins, first.VerticalPin);

            UpdateFieldLabels(first);
            RefreshSingleFields(first, readOnly);

            if (_hint != null) {
                _hint.Text = first.IsFill
                    ? "已铺满父容器，四边边距决定留白，画布手柄已隐藏防误触。"
                    : "宽、高可分别留空，恢复自动尺寸。";
            }
        } finally {
            _refreshing = false;
        }
    }

    void UpdateFieldLabels(FreePlacement first) {
        (string h1, string h2, string? h2Placeholder) = first.HorizontalPin switch {
            HorizontalPin.Left => ("左", "宽", "自动"),
            HorizontalPin.Right => ("右", "宽", "自动"),
            HorizontalPin.Center => ("水平偏移", "宽", "自动"),
            HorizontalPin.Stretch => ("左", "右", null),
            _ => ("左", "宽", "自动")
        };
        _hLabel1.Text = h1;
        _hLabel2.Text = h2;
        _hField2.PlaceholderText = h2Placeholder;
        AutomationProperties.SetName(_hField1, $"{h1}（DIP）");
        AutomationProperties.SetName(_hField2, $"{h2}（DIP）");

        (string v1, string v2, string? v2Placeholder) = first.VerticalPin switch {
            VerticalPin.Top => ("上", "高", "自动"),
            VerticalPin.Bottom => ("下", "高", "自动"),
            VerticalPin.Center => ("垂直偏移", "高", "自动"),
            VerticalPin.Stretch => ("上", "下", null),
            _ => ("上", "高", "自动")
        };
        _vLabel1.Text = v1;
        _vLabel2.Text = v2;
        _vField2.PlaceholderText = v2Placeholder;
        AutomationProperties.SetName(_vField1, $"{v1}（DIP）");
        AutomationProperties.SetName(_vField2, $"{v2}（DIP）");
    }

    void RefreshSingleFields(FreePlacement first, bool readOnly) {
        _hField1.IsReadOnly = _hField2.IsReadOnly = _vField1.IsReadOnly = _vField2.IsReadOnly = readOnly;
        var host = _context!.SelectedHosts.Count > 0 ? _context.SelectedHosts[0] : null;
        if (readOnly && host != null && host.Parent is FreeCanvas canvas && canvas.TryGetPreview(host, out var rect)) {
            var size = canvas.Bounds.Size;
            _hField1.Text = FormatPreview(first.HorizontalPin switch {
                HorizontalPin.Left or HorizontalPin.Stretch => rect.Left,
                HorizontalPin.Right => size.Width - rect.Right,
                HorizontalPin.Center => (rect.Left + rect.Width / 2) - size.Width / 2,
                _ => rect.Left
            });
            _hField2.Text = FormatPreview(first.HorizontalPin == HorizontalPin.Stretch
                ? size.Width - rect.Right
                : rect.Width);
            _vField1.Text = FormatPreview(first.VerticalPin switch {
                VerticalPin.Top or VerticalPin.Stretch => rect.Top,
                VerticalPin.Bottom => size.Height - rect.Bottom,
                VerticalPin.Center => (rect.Top + rect.Height / 2) - size.Height / 2,
                _ => rect.Top
            });
            _vField2.Text = FormatPreview(first.VerticalPin == VerticalPin.Stretch
                ? size.Height - rect.Bottom
                : rect.Height);
            return;
        }

        _hField1.Text = Format(first.HorizontalPin switch {
            HorizontalPin.Right => first.Right,
            HorizontalPin.Center => first.OffsetX,
            _ => first.Left
        });
        _hField2.Text = first.HorizontalPin == HorizontalPin.Stretch
            ? Format(first.Right)
            : FormatOptional(first.Width);

        _vField1.Text = Format(first.VerticalPin switch {
            VerticalPin.Bottom => first.Bottom,
            VerticalPin.Center => first.OffsetY,
            _ => first.Top
        });
        _vField2.Text = first.VerticalPin == VerticalPin.Stretch
            ? Format(first.Bottom)
            : FormatOptional(first.Height);

        if (!readOnly) {
            _hField1.Tag = _hField1.Text;
            _hField2.Tag = _hField2.Text;
            _vField1.Tag = _vField1.Text;
            _vField2.Tag = _vField2.Text;
        }
    }

    static string Format(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
    static string FormatPreview(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
    static string? FormatOptional(double? value) => value?.ToString("0.##", CultureInfo.CurrentCulture);

    void OnKeyDown(object? sender, KeyEventArgs e) {
        if (_context == null || sender is not TextBox field || e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        if (e.Key == Key.Enter)
            Commit(field);
        else
            Refresh();
        field.SelectAll();
    }

    void OnLostFocus(object? sender, RoutedEventArgs e) => Commit((TextBox)sender!);

    void Commit(TextBox field) {
        if (_refreshing || _context == null || _context.IsPreviewing ||
            _context.Lifetime.IsCancellationRequested || _first is not { } first)
            return;

        bool valid = double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
            double.IsFinite(value);

        if (_multi) {
            if (valid)
                MoveMulti(field == _hField1, value);
            Refresh();
            return;
        }

        if (string.Equals(field.Text ?? string.Empty, (field.Tag as string) ?? string.Empty, StringComparison.Ordinal))
            return;

        if (field == _hField2) {
            if (first.HorizontalPin == HorizontalPin.Stretch) {
                if (valid)
                    first.Right = value;
            } else {
                bool auto = string.IsNullOrWhiteSpace(field.Text);
                if (auto || valid && value is >= FreePlacement.MinDimension and <= FreePlacement.MaxDimension)
                    first.Width = auto ? null : value;
            }
        } else if (field == _vField2) {
            if (first.VerticalPin == VerticalPin.Stretch) {
                if (valid)
                    first.Bottom = value;
            } else {
                bool auto = string.IsNullOrWhiteSpace(field.Text);
                if (auto || valid && value is >= FreePlacement.MinDimension and <= FreePlacement.MaxDimension)
                    first.Height = auto ? null : value;
            }
        } else if (valid) {
            if (field == _hField1) {
                if (first.HorizontalPin == HorizontalPin.Stretch)
                    first.Left = value;
                else
                    MoveSingle(horizontal: true, value);
            } else if (field == _vField1) {
                if (first.VerticalPin == VerticalPin.Stretch)
                    first.Top = value;
                else
                    MoveSingle(horizontal: false, value);
            }
        }

        Refresh();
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
        if (_context == null || _context.IsPreviewing || _context.Lifetime.IsCancellationRequested || _first is not { } first)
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
