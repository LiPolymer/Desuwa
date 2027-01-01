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
    const int OpenMs = 145, CloseMs = 90;
    MotionTrack? _reveal;
    PixelPoint _travel;
    internal PixelPoint RevealOffset { get; private set; }
    bool _closingFromChrome;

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
        _frame.CloseTool.Click += (_, _) => DismissAnimated();
        _frame.ResizeGrip.PointerPressed += OnResize;
        _frame.ResizeGrip.Bind(IsVisibleProperty, this.GetObservable(CanResizeProperty));
        Opened += (_, _) => {
            if (!ShowTitleBar) return;
            _reveal ??= new MotionTrack(_frame, ApplyReveal);
            if (!Motion.Enabled) {
                _reveal.Snap(1);
                return;
            }
            _travel = RevealTravel();
            _reveal.Snap(0);
            _reveal.ToWindow(1, OpenMs, MotionEase.WindowEnter);
        };
        Activated += (_, _) => CancelDismiss();
        Closing += (_, _) => {
            // A direct close supersedes a pending gesture even if the direct close is vetoed.
            if (!_closingFromChrome) return;
            _closingFromChrome = false;
            _frame.IsHitTestVisible = true;
            _reveal!.Snap(1);
        };
        Closed += (_, _) => {
            _closingFromChrome = false;
            _reveal?.Cancel();
        };
    }

    PixelPoint RevealTravel() {
        // Move the actual window. A region only clips the backdrop, leaving the DWM
        // border, shadow and composition surface on different animation frames.
        var location = Position;
        var size = PixelSize.FromSize(ClientSize, RenderScaling);
        var center = new PixelPoint(location.X + size.Width / 2, location.Y + size.Height / 2);
        var direction = new PixelPoint(0, -1);
        if (Owner is Window owner) {
            var origin = owner.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } trigger &&
                         TopLevel.GetTopLevel(trigger) == owner
                ? trigger.PointToScreen(new Rect(trigger.Bounds.Size).Center)
                : owner.PointToScreen(new Rect(owner.ClientSize).Center);
            direction = origin - center;
        }
        double length = Math.Sqrt((double)direction.X * direction.X + (double)direction.Y * direction.Y);
        if (length == 0) return default;
        var offset = new PixelPoint((int)Math.Round(10 * RenderScaling * direction.X / length),
            (int)Math.Round(10 * RenderScaling * direction.Y / length));
        if (Screens.ScreenFromWindow(this) is { } screen && screen.WorkingArea.Contains(new PixelRect(location, size))) {
            var area = screen.WorkingArea;
            offset = new PixelPoint(Math.Clamp(offset.X, area.X - location.X, area.Right - size.Width - location.X),
                Math.Clamp(offset.Y, area.Y - location.Y, area.Bottom - size.Height - location.Y));
        }
        return offset;
    }

    void ApplyReveal(double progress) {
        _frame.Opacity = .5 + .5 * progress;
        var next = new PixelPoint((int)Math.Round(_travel.X * (1 - progress)), (int)Math.Round(_travel.Y * (1 - progress)));
        if (next == RevealOffset) return;
        var position = Position - RevealOffset + next;
        RevealOffset = next;
        Position = position;
    }

    internal void CancelDismiss() {
        if (!_closingFromChrome) return;
        _closingFromChrome = false;
        _frame.IsHitTestVisible = true;
        _reveal!.ToWindow(1, OpenMs, MotionEase.WindowEnter);
    }

    // Only user gestures defer Close. Owner shutdown and direct Close calls stay synchronous.
    internal void DismissAnimated() {
        if (_closingFromChrome) return;
        if (!ShowTitleBar || _reveal == null) {
            Close();
            return;
        }
        _closingFromChrome = true;
        _frame.IsHitTestVisible = false;
        _reveal.ToWindow(0, CloseMs, MotionEase.WindowExit, FinishClose);
    }

    void FinishClose() {
        _closingFromChrome = false;
        Close();
        // A Closing handler on this window or an owned child can veto the close.
        if (IsVisible) {
            _frame.IsHitTestVisible = true;
            _reveal!.Snap(1);
        }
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
    protected virtual void OnEscape() => DismissAnimated();
}
