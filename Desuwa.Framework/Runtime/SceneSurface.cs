using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public enum FrameRateMode {
    Fixed,
    VSync,
    Unlimited,
}

public sealed class SceneSurface : Decorator, IDisposable {
    internal FramePacer Pacer { get; }
    internal event Action? PresentationChanged;
    public bool IsExplicitlyPaused { get; private set; }
    public bool IsAutomaticallyPaused { get; private set; }
    public bool IsPresenting => Pacer.IsPresenting;

    readonly Dictionary<Guid, ElementContext> _contexts = [];
    ElementHost _root;
    readonly IDisposable? _previewStack;
    readonly List<IPreviewPointerTarget> _observers = [];
    Action? _pointerChanged;
    bool _disposed;

    internal SceneSession Session { get; }
    internal DriverEngine Drivers { get; private set; }
    public SceneDocument Document => Session.Presentation;
    public VariableOverrides VariableOverrides => Session.VariableOverrides;
    public IServiceProvider Services => Session.Services;
    public PluginRegistry Registry => Session.Registry;
    public string? DisplayName { get; }
    public ElementContext Root => _root.Context;
    public IEnumerable<ElementHost> Hosts => _contexts.Values.Select(static context => context.Host);
    public bool IsPaused => Pacer.IsPaused;
    // Observing these counters must never subscribe to FrameTick and wake an idle scene.
    public long DeliveredFrames => Pacer.DeliveredFrames;
    public bool IsFrameLoopRunning => Pacer.IsRunning;
    public Point? PointerPosition { get; private set; }
    public Point? NormalizedPointer { get; private set; }
    public bool NeedsPointerPreview => _observers.Count != 0 || _pointerChanged != null || Drivers.NeedsPointer;

    public int TargetFps {
        get => Pacer.TargetFps;
        set => Pacer.TargetFps = value;
    }

    public FrameRateMode FrameRateMode {
        get => Pacer.FrameRateMode;
        set => Pacer.FrameRateMode = value;
    }

    public double DisplayRefreshRateHz {
        get => Pacer.DisplayRefreshRateHz;
        set => Pacer.DisplayRefreshRateHz = value;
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
                Pacer.Tick += value;
        }
        remove => Pacer.Tick -= value;
    }

    internal void NotifyChildrenChanged() => ChildrenChanged?.Invoke();

    internal SceneSurface(SceneSession session, string? displayName, ElementHost? target = null,
        IReadOnlyList<Modifier>? originals = null, Element? draft = null) {
        Session = session;
        DisplayName = displayName;
        Pacer = new FramePacer(session.Scheduler, OnPresentationChanged);
        if (session.IsPreview)
            IsHitTestVisible = false;
        ClipToBounds = true;
        if (target != null) {
            // Borrow the mounted view and its clock, never reparent or dispose it.
            _root = target;
            _contexts.Add(draft!.Id, target.Context);
            Drivers = new DriverEngine(target.Context.Surface, Document.Variables);
            try {
                _previewStack = target.Chain.PreviewStack(originals!, draft.Modifiers, Drivers);
            } catch {
                Drivers.Dispose();
                Pacer.Dispose();
                throw;
            }
            return;
        }
        Drivers = new DriverEngine(this);
        _root = new ElementHost(this, Document.Root, null);
        Child = _root;
        // Mount samples preview-safe drivers at t=0 before freezing the still. No surface is presenting yet.
        if (session.Purpose == ScenePurpose.Thumbnail) SetPaused(true);
    }

    internal void Remount() {
        if (_previewStack != null) return;
        Drivers.Dispose();
        _root.Dispose();
        Child = null;
        Drivers = new DriverEngine(this);
        _root = new ElementHost(this, Document.Root, null);
        Child = _root;
        NotifyPointerPreviewRequirementChanged();
    }

    public bool TryGetVariableValue(Guid id, out DriverValue value) => Drivers.TryGetVariableValue(id, out value);

    /// <summary>Reads a compiled operation's last result without waking the surface.</summary>
    public bool TryGetDriverResult(IDrivable model, Guid operationId, out DriverResult result) =>
        Drivers.TryGetDriverResult(model, operationId, out result);

    public bool TryGetBranchResult(IDrivable model, Guid operationId, string branch, out DriverResult result) =>
        Drivers.TryGetDriverResult(model, operationId, out result, branch);

    /// <summary>Temporarily bypasses a slot on this surface without changing the scene document.</summary>
    public void SetDriverBypass(IDrivable model, string slotId, bool bypass) =>
        Drivers.SetDriverBypass(model, slotId, bypass);

    public bool IsVariableOverrideBypassed(Guid id) => Drivers.IsVariableOverrideBypassed(id);

    /// <summary>Temporarily renders an exposed variable using its base value on this surface.</summary>
    public void SetVariableOverrideBypass(Guid id, bool bypass) =>
        Drivers.SetVariableOverrideBypass(id, bypass);

    public IDisposable WatchVariables(IEnumerable<Guid> ids) => Drivers.WatchVariables(ids);
    public bool WouldCreateVariableCycle(Guid fromVariableId, Guid candidateTargetId) =>
        Drivers.WouldCreateCycle(fromVariableId, candidateTargetId);

    public ElementContext? Find(Guid id) => _contexts.GetValueOrDefault(id);
    public ElementHost? FindHost(Guid id) => _contexts.TryGetValue(id, out var context) ? context.Host : null;

    /// <summary>Gets the live nested session and surface of a mounted <see cref="Prefabs.PrefabElement"/> for in-place editing.</summary>
    public bool TryGetPrefabTarget(Guid elementId, out SceneSession? session, out SceneSurface? surface, out Action<bool>? setInPlaceEditing) {
        if (_contexts.TryGetValue(elementId, out var ctx) &&
            ctx.Host.View is Prefabs.PrefabElementView view &&
            view.SubSession != null &&
            view.SubSurface != null) {
            session = view.SubSession;
            surface = view.SubSurface;
            setInPlaceEditing = view.SetInPlaceEditing;
            return true;
        }
        session = null;
        surface = null;
        setInPlaceEditing = null;
        return false;
    }

    public void SetPaused(bool paused) {
        if (_disposed || IsExplicitlyPaused == paused)
            return;
        IsExplicitlyPaused = paused;
        UpdatePause();
    }

    public void SetAutomaticPause(bool paused) {
        if (_disposed || IsAutomaticallyPaused == paused)
            return;
        IsAutomaticallyPaused = paused;
        UpdatePause();
    }

    void UpdatePause() {
        bool pause = IsExplicitlyPaused || IsAutomaticallyPaused;
        if (pause != IsPaused) {
            Pacer.IsPaused = pause;
            PausedChanged?.Invoke(pause);
        } else {
            PresentationChanged?.Invoke();
        }
    }

    void OnPresentationChanged() => PresentationChanged?.Invoke();

    internal void NotifyPointerPreviewRequirementChanged() => PointerPreviewRequirementChanged?.Invoke();

    internal void ObservePointer(IPreviewPointerTarget context) {
        bool had = NeedsPointerPreview;
        _observers.Add(context);
        if (!had && NeedsPointerPreview)
            PointerPreviewRequirementChanged?.Invoke();
    }

    internal void ForgetPointer(IPreviewPointerTarget context) {
        bool had = NeedsPointerPreview;
        _observers.Remove(context);
        if (had && !NeedsPointerPreview)
            PointerPreviewRequirementChanged?.Invoke();
    }

    internal void Observe(ModifierContext context) => ObservePointer(context);
    internal void Forget(ModifierContext context) => ForgetPointer(context);

    // Only preview hover and desktop pointer coordinates when Explorer or the editor owns input.
    // Do not synthesize presses or let hover preview tunnel through another component or a clip.
    public void PreviewPointer(Point? point) {
        if (_previewStack != null) {
            _root.Context.Surface.PreviewPointer(point);
            return;
        }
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
        foreach (var context in _observers.ToArray())
            context.SetPreviewPointerOver(hit != null && (hit == context.Layer || context.Layer.IsVisualAncestorOf(hit)));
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
            Pacer.Attach(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        Pacer.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    internal void Register(ElementContext context) => _contexts.Add(context.Element.Id, context);
    internal void Unregister(ElementContext context) => _contexts.Remove(context.Element.Id);

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        Pacer.Dispose();
        ChildrenChanged = null;
        PresentationChanged = null;
        _pointerChanged = null;
        PausedChanged = null;
        PointerPreviewRequirementChanged = null;
        Session.Release(this);
        _previewStack?.Dispose();
        Drivers.Dispose();
        if (_previewStack == null) _root.Dispose();
        Child = null;
    }
}
