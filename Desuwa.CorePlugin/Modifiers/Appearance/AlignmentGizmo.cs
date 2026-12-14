using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using MediaBrushes = Avalonia.Media.Brushes;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal sealed class AlignmentGizmo : InsetGizmo<AlignmentModifier, AlignmentRuntime> {
    static readonly BoxShadows PanelShadow = new(new BoxShadow { Blur = 14, OffsetY = 4, Color = Color.FromArgb(48, 0, 0, 0) });

    readonly Border _panel = new() {
        Width = 224, Height = 66, CornerRadius = new CornerRadius(7),
        BorderThickness = new Thickness(1), Padding = new Thickness(4),
        BoxShadow = PanelShadow
    };
    readonly UniformGrid _grid = new() { Columns = 5, Rows = 2, ColumnSpacing = 2, RowSpacing = 2 };
    readonly Border[] _choices = new Border[8];
    IBrush _text = null!, _selectedText = null!, _hoverBackground = null!;
    Cursor? _cursor;
    int _hovered = -1;

    protected override void CreateHandles() {
        _text = Brush("TextFillColorPrimaryBrush", MediaBrushes.Black);
        _selectedText = Brush("TextOnAccentFillColorPrimaryBrush", MediaBrushes.White);
        _hoverBackground = Brush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)));
        _panel.Background = Brush("SolidBackgroundFillColorBaseBrush", MediaBrushes.White);
        _panel.BorderBrush = Brush("CardStrokeColorDefaultBrush", Accent);
        _panel.Child = _grid;
        Children.Add(_panel);
        _cursor = new Cursor(StandardCursorType.Hand);
        for (int i = 0; i < _choices.Length; i++) {
            var axis = i < 4 ? "水平" : "垂直";
            var label = i < 4 ? AlignmentInspector.HorizontalLabels[i] : AlignmentInspector.VerticalLabels[i - 4];
            if (i % 4 == 0)
                _grid.Children.Add(Label(axis));
            var cell = _choices[i] = new Border {
                Cursor = _cursor, CornerRadius = new CornerRadius(4), Child = Label(label)
            };
            cell.Tag = i;
            cell.PointerEntered += OnCellPointerEntered;
            cell.PointerExited += OnCellPointerExited;
            AutomationProperties.SetName(cell, axis + label);
            _grid.Children.Add(cell);
        }
    }

    protected override void DisposeHandles() {
        for (int i = 0; i < _choices.Length; i++) {
            if (_choices[i] is { } cell) {
                cell.PointerEntered -= OnCellPointerEntered;
                cell.PointerExited -= OnCellPointerExited;
                cell.Cursor = null;
            }
        }
        _cursor?.Dispose();
        _cursor = null;
        _hovered = -1;
    }

    void OnCellPointerEntered(object? sender, PointerEventArgs e) {
        if (sender is Border { Tag: int index } && _hovered != index) {
            _hovered = index;
            UpdateCellVisuals();
        }
    }

    void OnCellPointerExited(object? sender, PointerEventArgs e) {
        if (sender is Border { Tag: int index } && _hovered == index) {
            _hovered = -1;
            UpdateCellVisuals();
        }
    }

    TextBlock Label(string text) => new() {
        Text = text, FontSize = 12, Foreground = _text,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    protected override void UpdateHandles() {
        var bounds = new Rect(Context.TargetSize).TransformToAABB(Context.LocalToOverlay);
        _panel.IsVisible = bounds.Intersects(new Rect(Context.OverlaySize));
        var y = bounds.Top - _panel.Height - 8;
        if (y < 0)
            y = bounds.Bottom + 8;
        SetLeft(_panel, Math.Clamp(bounds.Center.X - _panel.Width / 2, 0, Math.Max(0, Width - _panel.Width)));
        SetTop(_panel, Math.Clamp(y, 0, Math.Max(0, Height - _panel.Height)));
        UpdateCellVisuals();
    }

    void UpdateCellVisuals() {
        for (int i = 0; i < _choices.Length; i++) {
            var selected = i == (int)Runtime.Horizontal || i == 4 + (int)Runtime.Vertical;
            _choices[i].Background = selected ? Accent : i == _hovered ? _hoverBackground : MediaBrushes.Transparent;
            ((TextBlock)_choices[i].Child!).Foreground = selected ? _selectedText : _text;
        }
    }

    int Hit(Point point) {
        if (_panel.IsVisible && this.TranslatePoint(point, _grid) is { } local) {
            for (int i = 0; i < _choices.Length; i++) {
                if (_choices[i].Bounds.Contains(local))
                    return i;
            }
        }
        return -1;
    }

    protected override IGizmoGesture? BeginGesture(GizmoPointer pointer) {
        var choice = Hit(pointer.Position);
        if (choice < 0)
            return null;
        var gesture = new Pick(this);
        gesture.Preview(choice);
        return gesture;
    }

    sealed class Pick(AlignmentGizmo gizmo) : IGizmoGesture {
        readonly HorizontalAlignment _horizontal = gizmo.Target.Horizontal;
        readonly VerticalAlignment _vertical = gizmo.Target.Vertical;
        int _choice = -1;

        internal void Preview(int choice) {
            if (_choice == choice)
                return;
            _choice = choice;
            gizmo.Runtime.Align(choice is >= 0 and < 4 ? (HorizontalAlignment)choice : _horizontal,
                choice >= 4 ? (VerticalAlignment)(choice - 4) : _vertical);
            gizmo.UpdateHandles();
        }

        public void Update(GizmoPointer pointer) => Preview(gizmo.Hit(pointer.Position));

        public void Complete(GizmoPointer pointer) {
            var choice = gizmo.Hit(pointer.Position);
            var target = gizmo.Target;
            if (choice >= 0 && target.Horizontal == _horizontal && target.Vertical == _vertical) {
                if (choice < 4)
                    target.Horizontal = (HorizontalAlignment)choice;
                else
                    target.Vertical = (VerticalAlignment)(choice - 4);
            }
            Cancel();
        }

        public void Cancel() {
            gizmo.Runtime.Update(gizmo.Target);
            gizmo.UpdateHandles();
        }
    }
}
