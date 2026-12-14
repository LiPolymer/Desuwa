using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public enum FrameRateMode {
    Fixed,
    VSync,
    Unlimited,
}

public sealed class SceneSurface : Decorator, IDisposable {
    readonly FramePacer _pacer;

    readonly Dictionary<Guid, ElementContext> _contexts = [];
    readonly ElementHost _root;
    readonly List<ModifierContext> _observers = [];
    Action? _pointerChanged;
    bool _disposed;

    internal SceneSession Session { get; }
    public string? DisplayName { get; }
    public ElementContext Root => _root.Context;
    public IEnumerable<ElementHost> Hosts => _contexts.Values.Select(static context => context.Host);
    public bool IsPaused => _pacer.IsPaused;
    // Observing these counters must never subscribe to FrameTick and wake an idle scene.
    public long DeliveredFrames => _pacer.DeliveredFrames;
    public bool IsFrameLoopRunning => _pacer.IsRunning;
    public Point? PointerPosition { get; private set; }
    public Point? NormalizedPointer { get; private set; }
    public bool NeedsPointerPreview => _observers.Count != 0 || _pointerChanged != null;

    public int TargetFps {
        get => _pacer.TargetFps;
        set => _pacer.TargetFps = value;
    }

    public FrameRateMode FrameRateMode {
        get => _pacer.FrameRateMode;
        set => _pacer.FrameRateMode = value;
    }

    public double DisplayRefreshRateHz {
        get => _pacer.DisplayRefreshRateHz;
        set => _pacer.DisplayRefreshRateHz = value;
    }

    public event Action? ChildrenChanged;
    public event Action<bool>? PausedChanged;
    public event Action? PointerPreviewRequirementChanged;

    public event Action? PointerChanged {
        add {
            bool had = NeedsPointerPreview;
            _pointerChanged += value;
            if (!had && NeedsPointerPreview)
                PointerPreviewRequirementChanged?.Invoke();
        }
        remove {
            bool had = NeedsPointerPreview;
            _pointerChanged -= value;
            if (had && !NeedsPointerPreview)
                PointerPreviewRequirementChanged?.Invoke();
        }
    }

    public event Action<TimeSpan>? FrameTick {
        add {
            if (!_disposed)
                _pacer.Tick += value;
        }
        remove => _pacer.Tick -= value;
    }

    internal void NotifyChildrenChanged() => ChildrenChanged?.Invoke();

    internal SceneSurface(SceneSession session, string? displayName) {
        Session = session;
        DisplayName = displayName;
        _pacer = new FramePacer(session.Purpose == ScenePurpose.Thumbnail);
        if (session.IsPreview)
            IsHitTestVisible = false;
        ClipToBounds = true;
        _root = new ElementHost(this, session.Document.Root, null);
        Child = _root;
    }

    public ElementContext? Find(Guid id) => _contexts.GetValueOrDefault(id);
    public ElementHost? FindHost(Guid id) => _contexts.TryGetValue(id, out var context) ? context.Host : null;

    public void SetPaused(bool paused) {
        if (_disposed || IsPaused == paused)
            return;
        _pacer.IsPaused = paused;
        PausedChanged?.Invoke(paused);
    }

    internal void Observe(ModifierContext context) {
        bool had = NeedsPointerPreview;
        _observers.Add(context);
        if (!had && NeedsPointerPreview)
            PointerPreviewRequirementChanged?.Invoke();
    }

    internal void Forget(ModifierContext context) {
        bool had = NeedsPointerPreview;
        _observers.Remove(context);
        if (had && !NeedsPointerPreview)
            PointerPreviewRequirementChanged?.Invoke();
    }

    // Only preview hover and desktop pointer coordinates when Explorer or the editor owns input.
    // Do not synthesize presses or let hover preview tunnel through another component or a clip.
    public void PreviewPointer(Point? point) {
        if (!NeedsPointerPreview)
            return;
        var inside = point is { } p && Bounds.Width > 0 && Bounds.Height > 0 && new Rect(Bounds.Size).Contains(p);
        Point? position = inside ? point : null;
        Point? normalized = inside
            ? new Point(Math.Clamp(point!.Value.X / Bounds.Width, 0, 1), Math.Clamp(point.Value.Y / Bounds.Height, 0, 1))
            : null;

        if (PointerPosition != position || NormalizedPointer != normalized) {
            PointerPosition = position;
            NormalizedPointer = normalized;
            _pointerChanged?.Invoke();
        }

        if (_observers.Count == 0)
            return;
        var hit = position is { } pos ? HitTestPointer(pos) : null;
        foreach (var context in _observers)
            context.PreviewPointer(hit != null && (hit == context.Layer || context.Layer.IsVisualAncestorOf(hit)));
    }

    Visual? HitTestPointer(Point position) {
        if (Session.Purpose != ScenePurpose.Preview)
            return this.InputHitTest(position) as Visual;

        // InputHitTest prunes the non-interactive preview surface. Start at its child
        // so normal hit ordering, clips and disabled layers still apply inside the scene.
        return this.TranslatePoint(position, _root) is { } local ? _root.InputHitTest(local) as Visual : null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        if (!_disposed)
            _pacer.Attach(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _pacer.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    internal void Register(ElementContext context) => _contexts.Add(context.Element.Id, context);
    internal void Unregister(ElementContext context) => _contexts.Remove(context.Element.Id);

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _pacer.Dispose();
        _pointerChanged = null;
        PausedChanged = null;
        PointerPreviewRequirementChanged = null;
        Session.Release(this);
        _root.Dispose();
        Child = null;
    }
}
