using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Desuwa.CorePlugin.Controls;

internal readonly record struct SegmentedOption(string Label, Func<Control> IconFactory);

internal sealed class SegmentedChoice : Border {
    static readonly IBrush TrackFallback = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128));
    static readonly IBrush BorderFallback = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
    static readonly IBrush SelectedFallback = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));
    static readonly IBrush HoverFallback = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128));
    static readonly IBrush AccentFallback = Brushes.DodgerBlue;
    static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    readonly UniformGrid _grid = new() { Rows = 1, ColumnSpacing = 2 };
    readonly List<SegmentItem> _items = [];
    int _selectedIndex = -1;

    internal event Action<int>? SelectionChanged;

    internal int SelectedIndex {
        get => _selectedIndex;
        set {
            if (_selectedIndex == value)
                return;
            _selectedIndex = value;
            UpdateVisuals();
        }
    }

    internal SegmentedChoice(IReadOnlyList<SegmentedOption> options) {
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(2);
        BorderThickness = new Thickness(1);
        Child = _grid;
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        SetOptions(options);
        ApplyTheme();
    }

    internal void SetOptions(IReadOnlyList<SegmentedOption> options) {
        _items.Clear();
        _grid.Children.Clear();
        _grid.Columns = Math.Max(1, options.Count);

        for (int i = 0; i < options.Count; i++) {
            int index = i;
            var option = options[i];
            var icon = option.IconFactory();
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 0, 2);

            var indicator = new Border {
                Width = 18,
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2),
                IsHitTestVisible = false,
                IsVisible = false
            };

            var content = new Grid {
                Children = { icon, indicator }
            };

            var cell = new Border {
                Height = 32,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                Cursor = HandCursor,
                Child = content
            };
            ToolTip.SetTip(cell, option.Label);
            AutomationProperties.SetName(cell, option.Label);

            var item = new SegmentItem(cell, indicator);
            cell.PointerEntered += (_, _) => {
                item.Hovered = true;
                UpdateItemVisual(index, item);
            };
            cell.PointerExited += (_, _) => {
                item.Hovered = false;
                UpdateItemVisual(index, item);
            };
            cell.PointerPressed += (_, e) => {
                if (!IsEnabled || !e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
                    return;
                e.Handled = true;
                if (_selectedIndex == index)
                    return;
                _selectedIndex = index;
                UpdateVisuals();
                SelectionChanged?.Invoke(index);
            };

            _items.Add(item);
            _grid.Children.Add(cell);
        }

        UpdateVisuals();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        ApplyTheme();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == IsEnabledProperty) {
            Opacity = IsEnabled ? 1 : 0.6;
            ApplyTheme();
        }
    }

    void ApplyTheme() {
        Background = ResolveBrush("ControlAltFillColorSecondaryBrush", TrackFallback);
        BorderBrush = ResolveBrush("ControlStrokeColorDefaultBrush", BorderFallback);
        UpdateVisuals();
    }

    void UpdateVisuals() {
        for (int i = 0; i < _items.Count; i++)
            UpdateItemVisual(i, _items[i]);
    }

    void UpdateItemVisual(int index, SegmentItem item) {
        bool selected = index == _selectedIndex;
        item.Indicator.IsVisible = selected;
        item.Indicator.Background = ResolveBrush("AccentFillColorDefaultBrush", AccentFallback);
        if (selected) {
            item.Container.Background = ResolveBrush("ControlFillColorDefaultBrush", SelectedFallback);
            item.Container.BorderBrush = ResolveBrush("ControlStrokeColorDefaultBrush", BorderFallback);
        } else {
            item.Container.Background = item.Hovered && IsEnabled
                ? ResolveBrush("SubtleFillColorSecondaryBrush", HoverFallback)
                : Brushes.Transparent;
            item.Container.BorderBrush = Brushes.Transparent;
        }
    }

    IBrush ResolveBrush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush
            ? brush : fallback;

    sealed class SegmentItem(Border container, Border indicator) {
        public Border Container { get; } = container;
        public Border Indicator { get; } = indicator;
        public bool Hovered { get; set; }
    }
}
