using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Metadata;

namespace Desuwa.Framework.Editing;

/// <summary>
/// Editor tool chrome. Set <see cref="Heading"/> and <see cref="Body"/>, then call
/// <see cref="FloatingTool.ShowBeside"/> to follow the owner. The bottom-right 26 pixels
/// are reserved for the resize grip when <see cref="Window.CanResize"/> is enabled.
/// </summary>
public class FloatingToolWindow : Window {
    readonly FloatingToolFrame _frame = new();

    public FloatingToolWindow() {
        Width = 420;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = CanMinimize = CanMaximize = false;
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Mica, WindowTransparencyLevel.Transparent];
        this.Bind(TransparencyBackgroundFallbackProperty, this.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
        var background = new SolidColorBrush { Opacity = 0.82 };
        background.Bind(SolidColorBrush.ColorProperty, this.GetResourceObservable("SolidBackgroundFillColorBase"));
        Background = background;

        Content = _frame;
        _frame.DragRegion.PointerPressed += OnDrag;
        _frame.CloseTool.Click += (_, _) => Close();
        _frame.ResizeGrip.PointerPressed += OnResize;
        _frame.ResizeGrip.Bind(IsVisibleProperty, this.GetObservable(CanResizeProperty));
    }

    [Content]
    public Control? Body { get => _frame.BodyHost.Child; set => _frame.BodyHost.Child = value; }

    /// <summary>Caption shown on the draggable title bar. Also sets the native window title.</summary>
    public string? Heading {
        get => _frame.Caption.Text;
        set {
            _frame.Caption.Text = value;
            Title = $"Desuwa · {value}";
        }
    }

    /// <summary>Non-interactive content beside the heading, inside the drag region.</summary>
    public Control? HeaderDetail { get => _frame.DetailHost.Child; set => _frame.DetailHost.Child = value; }

    /// <summary>Interactive controls to the left of the close button.</summary>
    public Control? HeaderActions { get => _frame.ActionsHost.Child; set => _frame.ActionsHost.Child = value; }

    /// <summary>Disable for a custom title bar with its own drag regions and Escape handling.</summary>
    public bool ShowTitleBar { get => _frame.TitleBar.IsVisible; set => _frame.TitleBar.IsVisible = value; }

    protected void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (CanResize && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (!e.Handled && ShowTitleBar && e.Key == Key.Escape) {
            e.Handled = true;
            OnEscape();
        }
    }

    /// <summary>Override to cancel a local operation before closing the window.</summary>
    protected virtual void OnEscape() => Close();
}
