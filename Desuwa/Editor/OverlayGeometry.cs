using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Framework.Runtime;

namespace Desuwa.Editor;

// Only paths from active handles and outlines to this surface affect overlay coordinates.
internal sealed class OverlayGeometry {
    readonly SceneSurface _surface;
    readonly Action<bool> _sync;
    readonly HashSet<Visual> _path = [];
    readonly EventHandler<AvaloniaPropertyChangedEventArgs> _propertyChanged;
    readonly EventHandler _transformChanged;
    readonly Action _flush;
    bool _reparented;

    internal bool Pending { get; private set; }

    internal OverlayGeometry(SceneSurface surface, Action<bool> sync) {
        _surface = surface;
        _sync = sync;
        _propertyChanged = OnPropertyChanged;
        _transformChanged = (_, _) => Invalidate();
        _flush = Flush;
    }

    internal void Watch(Visual target) {
        for (Visual? v = target; v != null && v != _surface && _path.Add(v); v = v.GetVisualParent()) {
            v.PropertyChanged += _propertyChanged;
            if (v.RenderTransform is IMutableTransform transform)
                transform.Changed += _transformChanged;
        }
    }

    internal void Clear() {
        foreach (var v in _path) {
            v.PropertyChanged -= _propertyChanged;
            if (v.RenderTransform is IMutableTransform transform)
                transform.Changed -= _transformChanged;
        }
        _path.Clear();
        _reparented = false;
    }

    void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        var property = e.Property;
        if (property == Visual.RenderTransformProperty) {
            if (e.OldValue is IMutableTransform old)
                old.Changed -= _transformChanged;
            if (e.NewValue is IMutableTransform current)
                current.Changed += _transformChanged;
        } else if (property == Visual.VisualParentProperty) {
            _reparented = true;
        } else if (property != Visual.BoundsProperty && property != Visual.RenderTransformOriginProperty &&
                   property != Visual.HasMirrorTransformProperty && property != Visual.ClipToBoundsProperty &&
                   property != Visual.IsVisibleProperty) {
            return;
        }
        Invalidate();
    }

    internal void Invalidate() {
        if (Pending)
            return;
        Pending = true;
        Dispatcher.UIThread.Post(_flush, DispatcherPriority.Normal);
    }

    void Flush() {
        Pending = false;
        if (_path.Count != 0)
            _sync(_reparented);
    }
}
