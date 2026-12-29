using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Desuwa.Editor;

// All editor windows share the UI dispatcher. Only mounted, visible readouts keep it ticking.
internal sealed class PowerReadout : IDisposable {
    static readonly DispatcherTimer Clock = new() { Interval = TimeSpan.FromMilliseconds(150) };
    static Action? _tick;
    static PowerReadout() => Clock.Tick += static (_, _) => _tick?.Invoke();

    readonly Control _view;
    readonly Action _refresh;
    Rect _viewport;
    bool _running;

    internal PowerReadout(Control view, Action refresh) {
        _view = view;
        _refresh = refresh;
        view.EffectiveViewportChanged += OnViewport;
        view.SizeChanged += Sync;
        view.PropertyChanged += OnPropertyChanged;
        view.Loaded += Sync;
        view.Unloaded += Sync;
    }

    void OnViewport(object? sender, EffectiveViewportChangedEventArgs e) {
        _viewport = e.EffectiveViewport;
        Sync(sender, e);
    }

    void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == Visual.IsVisibleProperty) Sync(sender, e);
    }

    // A collapsed ancestor can leave the last viewport unchanged.
    void Tick() {
        if (_running && _view.IsEffectivelyVisible) _refresh();
    }

    void Sync(object? sender, EventArgs args) {
        if (!_view.IsLoaded || !_view.IsVisible || !_viewport.Intersects(new Rect(_view.Bounds.Size))) {
            Stop();
        } else if (!_running) {
            _running = true;
            _tick += Tick;
            if (!Clock.IsEnabled) Clock.Start();
            Tick();
        }
    }

    void Stop() {
        if (!_running) return;
        _running = false;
        _tick -= Tick;
        if (_tick == null) Clock.Stop();
    }

    public void Dispose() {
        Stop();
        _view.EffectiveViewportChanged -= OnViewport;
        _view.SizeChanged -= Sync;
        _view.PropertyChanged -= OnPropertyChanged;
        _view.Loaded -= Sync;
        _view.Unloaded -= Sync;
    }
}
