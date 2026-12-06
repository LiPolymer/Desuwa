using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class MainWindow : Window {
    readonly bool _enableTransparency;
    IPointer? _dragPointer;
    Point _grabOffset;
    Point _displayedPosition;

    public MainWindow() : this(false) {
    }

    public MainWindow(bool enableTransparency) {
        _enableTransparency = enableTransparency;
        InitializeComponent();

        if (enableTransparency) {
            Background = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            CanvasBackdrop.Opacity = 0.72;
        }

        Opened += (_, _) => SyncTransparencyReadout();
        PropertyChanged += (_, args) => {
            if (args.Property == ActualTransparencyLevelProperty)
                SyncTransparencyReadout();
        };
        DataContextChanged += (_, _) => {
            RefreshTokenPosition();
            ApplyBackdropOpacity();
            SyncTransparencyReadout();
        };
        CanvasSurface.SizeChanged += (_, _) => RefreshTokenPosition();
    }

    void OnClearBackdropChanged(object? sender, RoutedEventArgs e) => ApplyBackdropOpacity();

    void ApplyBackdropOpacity() {
        if (!_enableTransparency)
            return;

        CanvasBackdrop.Opacity = (DataContext as MainViewModel)?.ClearBackdrop == true ? 0.0 : 0.72;
    }

    void SyncTransparencyReadout() {
        if (DataContext is MainViewModel vm)
            vm.ActualTransparencyText = $"ActualTransparencyLevel: {ActualTransparencyLevel}";
    }

    void OnTakeover(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.TakeoverRequested?.Invoke();

    void OnUnderlay(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.UnderlayRequested?.Invoke();

    void OnDetach(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.DetachRequested?.Invoke();

    void OnProbe(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.ProbeRequested?.Invoke();

    void OnExit(object? sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.ExitRequested?.Invoke();

    void OnTokenPressed(object? sender, PointerPressedEventArgs e) {
        if (_dragPointer is not null || e.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;

        _grabOffset = e.GetPosition(DragToken);
        _dragPointer = e.Pointer;
        e.Pointer.Capture(DragToken);
        e.Handled = true;
    }

    void OnTokenMoved(object? sender, PointerEventArgs e) {
        if (e.Pointer != _dragPointer || DataContext is not MainViewModel vm)
            return;

        Point pointer = e.GetPosition(CanvasSurface);
        Point position = FitToken(new Point(pointer.X - _grabOffset.X, pointer.Y - _grabOffset.Y));
        if (position != _displayedPosition) {
            vm.DragPosition = position;
            DisplayToken(position);
        }

        e.Handled = true;
    }

    void OnTokenReleased(object? sender, PointerReleasedEventArgs e) {
        if (e.Pointer != _dragPointer || e.Properties.IsLeftButtonPressed)
            return;

        OnTokenMoved(sender, e);
        _dragPointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    void OnTokenCaptureLost(object? sender, PointerCaptureLostEventArgs e) {
        if (e.Pointer == _dragPointer)
            _dragPointer = null;
    }

    void RefreshTokenPosition() {
        if (DataContext is MainViewModel vm) {
            // A smaller window projects the token into reach without changing its saved canvas position.
            DisplayToken(FitToken(vm.DragPosition));
        }
    }

    Point FitToken(Point position) => new(
                                          Math.Clamp(position.X, 0, Math.Max(0, CanvasSurface.Bounds.Width - DragToken.Width)),
                                          Math.Clamp(position.Y, 0, Math.Max(0, CanvasSurface.Bounds.Height - DragToken.Height)));

    void DisplayToken(Point position) {
        _displayedPosition = position;
        Canvas.SetLeft(DragToken, position.X);
        Canvas.SetTop(DragToken, position.Y);
        TokenCoordinates.Text = $"{position.X:0.#}, {position.Y:0.#}";
    }
}