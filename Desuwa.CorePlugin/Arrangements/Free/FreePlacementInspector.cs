using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreePlacementInspector : UserControl, IInspector<FreePlacement> {
    static readonly HorizontalPin[] HorizontalPins = [
        HorizontalPin.Left, HorizontalPin.Center, HorizontalPin.Right, HorizontalPin.Stretch, HorizontalPin.Relative
    ];
    static readonly VerticalPin[] VerticalPins = [
        VerticalPin.Top, VerticalPin.Center, VerticalPin.Bottom, VerticalPin.Stretch, VerticalPin.Relative
    ];
    static readonly SegmentedOption[] HorizontalOptions = [
        new("靠左", AlignmentIcons.HorizontalLeft),
        new("水平居中", AlignmentIcons.HorizontalCenter),
        new("靠右", AlignmentIcons.HorizontalRight),
        new("水平拉伸", AlignmentIcons.HorizontalStretch),
        new("水平相对位置 · 按剩余空间的百分比定位", static () => new TextBlock { Text = "%", FontSize = 14 })
    ];
    static readonly SegmentedOption[] VerticalOptions = [
        new("靠上", AlignmentIcons.VerticalTop),
        new("竖直居中", AlignmentIcons.VerticalCenter),
        new("靠下", AlignmentIcons.VerticalBottom),
        new("竖直拉伸", AlignmentIcons.VerticalStretch),
        new("竖直相对位置 · 按剩余空间的百分比定位", static () => new TextBlock { Text = "%", FontSize = 14 })
    ];

    readonly AutoDimensionField _widthField, _heightField;
    readonly CheckBox _autoAlignCheck;
    readonly SegmentedChoice _hChoice, _vChoice;
    readonly FANumberBox _hDistance, _vDistance, _right, _bottom;
    readonly TextBlock _hLabel = new(), _vLabel = new();
    readonly Control _rightRow, _bottomRow;

    double _shownH = double.NaN, _shownV = double.NaN;
    InspectorContext? _context;
    FreePlacement? _first;
    bool _refreshing;

    public FreePlacementInspector() {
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
        ToolTip.SetTip(_autoAlignCheck, "拖动后按就近边缘对齐；选区中心吸附到父容器中线时，该方向改为居中。百分比定位始终保留");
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

        _hDistance = CreateDistanceBox(horizontal: true);
        _vDistance = CreateDistanceBox(horizontal: false);
        _right = CreateDistanceBox(horizontal: true, farInset: true);
        _bottom = CreateDistanceBox(horizontal: false, farInset: true);
        _rightRow = LabeledRow(new TextBlock { Text = "右边距" }, _right);
        _bottomRow = LabeledRow(new TextBlock { Text = "下边距" }, _bottom);
        AutomationProperties.SetName(_right, "右边距（DIP）");
        AutomationProperties.SetName(_bottom, "下边距（DIP）");
        Content = new StackPanel {
            Spacing = 10,
            Children = {
                _widthField, _heightField, _autoAlignCheck,
                LabeledRow(new TextBlock { Text = "水平对齐" }, _hChoice),
                LabeledRow(_hLabel, _hDistance), _rightRow,
                LabeledRow(new TextBlock { Text = "竖直对齐" }, _vChoice),
                LabeledRow(_vLabel, _vDistance), _bottomRow,
                new TextBlock {
                    Text = "拖动时按 Alt 暂停吸附，按 Shift 锁定方向或等比缩放，Esc 取消。",
                    FontSize = 12, Opacity = 0.75, TextWrapping = Avalonia.Media.TextWrapping.Wrap
                }
            }
        };
    }

    bool CanEdit => _context != null && !_context.IsPreviewing && !_context.Lifetime.IsCancellationRequested;

    static Avalonia.Controls.Grid LabeledRow(TextBlock caption, Control content) {
        var row = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("56,*"),
            ColumnSpacing = 10
        };
        caption.VerticalAlignment = VerticalAlignment.Center;
        Avalonia.Controls.Grid.SetColumn(content, 1);
        row.Children.Add(caption);
        row.Children.Add(content);
        return row;
    }

    FANumberBox CreateDistanceBox(bool horizontal, bool farInset = false) {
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
            if (_refreshing || !CanEdit || _first is not { } first)
                return;
            if (!double.IsFinite(e.NewValue)) {
                Refresh();
                return;
            }
            if (farInset) {
                if (horizontal && first.HorizontalPin == HorizontalPin.Stretch)
                    first.Right = LimitInset(e.NewValue, first.Left, ResolveContainerSize().Width);
                if (!horizontal && first.VerticalPin == VerticalPin.Stretch)
                    first.Bottom = LimitInset(e.NewValue, first.Top, ResolveContainerSize().Height);
            } else {
                double shown = horizontal ? _shownH : _shownV;
                if (Math.Abs(e.NewValue - shown) < 1e-6)
                    return;
                if (horizontal && first.HorizontalPin == HorizontalPin.Relative)
                    first.RelativeX = Math.Clamp(e.NewValue / 100, 0, 1);
                else if (!horizontal && first.VerticalPin == VerticalPin.Relative)
                    first.RelativeY = Math.Clamp(e.NewValue / 100, 0, 1);
                else if (horizontal && first.HorizontalPin == HorizontalPin.Stretch)
                    first.Left = LimitInset(e.NewValue, first.Right, ResolveContainerSize().Width);
                else if (!horizontal && first.VerticalPin == VerticalPin.Stretch)
                    first.Top = LimitInset(e.NewValue, first.Bottom, ResolveContainerSize().Height);
                else
                    MoveSingle(horizontal, e.NewValue);
            }
            Refresh();
        };
        return box;
    }

    static double LimitInset(double value, double opposite, double length) =>
        Math.Max(-FreePlacement.MaxDimension, Math.Min(value, length - opposite - FreePlacement.MinDimension));

    public void Mount(FreePlacement target, InspectorContext context) {
        _context = context;
        _first = target;
        target.PropertyChanged += OnPlacementChanged;
        FreePlacementGizmo.AutoAdjustAlignmentChanged += OnAutoAdjustChanged;
        context.PreviewChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        if (_first is not null)
            _first.PropertyChanged -= OnPlacementChanged;
        FreePlacementGizmo.AutoAdjustAlignmentChanged -= OnAutoAdjustChanged;
        if (_context is not null)
            _context.PreviewChanged -= Refresh;
        _first = null;
        _context = null;
    }

    void OnPlacementChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    void OnAutoAdjustChanged() {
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
            var host = _context.SelectedHosts.Count > 0 ? _context.SelectedHosts[0] : null;
            double measuredW = host?.Bounds.Width > 0 ? host.Bounds.Width : (first.Width ?? FreePlacement.MinDimension);
            double measuredH = host?.Bounds.Height > 0 ? host.Bounds.Height : (first.Height ?? FreePlacement.MinDimension);
            if (readOnly && host?.Parent is FreeCanvas previewCanvas && previewCanvas.TryGetPreview(host, out var previewRect)) {
                measuredW = previewRect.Width;
                measuredH = previewRect.Height;
            }

            _widthField.Update(first.Width, measuredW, first.HorizontalPin == HorizontalPin.Stretch, readOnly);
            _heightField.Update(first.Height, measuredH, first.VerticalPin == VerticalPin.Stretch, readOnly);

            _autoAlignCheck.IsChecked = FreePlacementGizmo.AutoAdjustAlignmentOnDrag;

            _hChoice.IsEnabled = !readOnly;
            _vChoice.IsEnabled = !readOnly;
            _hChoice.SelectedIndex = Array.IndexOf(HorizontalPins, first.HorizontalPin);
            _vChoice.SelectedIndex = Array.IndexOf(VerticalPins, first.VerticalPin);

            UpdateDistances(first, host, readOnly);
        } finally {
            _refreshing = false;
        }
    }

    void UpdateDistances(FreePlacement first, Framework.Runtime.ElementHost? host, bool readOnly) {
        _hDistance.IsEnabled = _vDistance.IsEnabled = _right.IsEnabled = _bottom.IsEnabled = !readOnly;
        _rightRow.IsVisible = first.HorizontalPin == HorizontalPin.Stretch;
        _bottomRow.IsVisible = first.VerticalPin == VerticalPin.Stretch;
        _hLabel.Text = first.HorizontalPin switch {
            HorizontalPin.Right => "右边距",
            HorizontalPin.Center => "中心偏移",
            HorizontalPin.Relative => "位置 %",
            _ => "左边距"
        };
        _vLabel.Text = first.VerticalPin switch {
            VerticalPin.Bottom => "下边距",
            VerticalPin.Center => "中心偏移",
            VerticalPin.Relative => "位置 %",
            _ => "上边距"
        };
        SetUnit(_hDistance, first.HorizontalPin == HorizontalPin.Relative, "水平", _hLabel.Text);
        SetUnit(_vDistance, first.VerticalPin == VerticalPin.Relative, "竖直", _vLabel.Text);
        double right = first.Right, bottom = first.Bottom;
        double hVal, vVal;
        if (readOnly && host?.Parent is FreeCanvas canvas && canvas.TryGetPreview(host, out var rect)) {
            var size = canvas.Bounds.Size;
            right = size.Width - rect.Right;
            bottom = size.Height - rect.Bottom;
            hVal = first.HorizontalPin switch {
                HorizontalPin.Right => size.Width - rect.Right,
                HorizontalPin.Relative => 100 * FreePlacement.Fraction(rect.Left, size.Width - rect.Width, first.RelativeX),
                HorizontalPin.Center => (rect.Left + rect.Width / 2) - size.Width / 2,
                _ => rect.Left
            };
            vVal = first.VerticalPin switch {
                VerticalPin.Bottom => size.Height - rect.Bottom,
                VerticalPin.Relative => 100 * FreePlacement.Fraction(rect.Top, size.Height - rect.Height, first.RelativeY),
                VerticalPin.Center => (rect.Top + rect.Height / 2) - size.Height / 2,
                _ => rect.Top
            };
        } else {
            hVal = first.HorizontalPin switch {
                HorizontalPin.Right => first.Right,
                HorizontalPin.Relative => 100 * first.RelativeX,
                HorizontalPin.Center => first.OffsetX,
                _ => first.Left
            };
            vVal = first.VerticalPin switch {
                VerticalPin.Bottom => first.Bottom,
                VerticalPin.Relative => 100 * first.RelativeY,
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
        _right.Value = Math.Round(right, 2);
        _bottom.Value = Math.Round(bottom, 2);
    }

    static void SetUnit(FANumberBox box, bool relative, string axis, string? label) {
        box.Minimum = relative ? 0 : -FreePlacement.MaxDimension;
        box.Maximum = relative ? 100 : FreePlacement.MaxDimension;
        AutomationProperties.SetName(box, relative ? $"{axis}相对位置（%）" : $"{axis}{label}（DIP）");
        ToolTip.SetTip(box, relative ? "0% 靠起点，50% 居中，100% 靠终点。拖动会更新比例。" : null);
    }

    void MoveSingle(bool horizontal, double value) {
        var first = _first!;
        double distance = horizontal
            ? first.HorizontalPin switch {
                HorizontalPin.Center => value - first.OffsetX,
                HorizontalPin.Right => first.Right - value,
                _ => value - first.Left
            }
            : first.VerticalPin switch {
                VerticalPin.Center => value - first.OffsetY,
                VerticalPin.Bottom => first.Bottom - value,
                _ => value - first.Top
            };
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

        first.ApplyDelta(delta, ResolveContainerSize(), hosts.Count > 0 ? hosts[0].Bounds.Size : default);
    }

    Size ResolveContainerSize() {
        if (_context!.SelectedHosts.Count > 0 && _context.SelectedHosts[0].GetVisualParent() is { } parent) {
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
