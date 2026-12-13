using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public sealed class SceneSurface : Decorator, IDisposable {
    readonly Dictionary<Guid, ElementContext> _contexts = [];
    readonly ElementHost _root;
    readonly List<ModifierContext> _observers = [];
    bool _disposed;

    internal SceneSession Session { get; }
    public string? DisplayName { get; }
    public ElementContext Root => _root.Context;
    public event Action? ChildrenChanged;
    internal void NotifyChildrenChanged() => ChildrenChanged?.Invoke();
    public bool NeedsPointerPreview => _observers.Count != 0;

    internal SceneSurface(SceneSession session, string? displayName) {
        Session = session;
        DisplayName = displayName;
        ClipToBounds = true;
        _root = new ElementHost(this, session.Document.Root, null);
        Child = _root;
    }

    public ElementContext? Find(Guid id) => _contexts.GetValueOrDefault(id);

    internal void Observe(ModifierContext context) => _observers.Add(context);
    internal void Forget(ModifierContext context) => _observers.Remove(context);

    // Only preview hover when Explorer or the editor owns input. Do not synthesize
    // presses or let the preview tunnel through another component or a clip.
    public void PreviewPointer(Point? point) {
        if (!NeedsPointerPreview)
            return;
        var hit = point is { } p && new Rect(Bounds.Size).Contains(p) ? this.InputHitTest(p) as Visual : null;
        foreach (var context in _observers)
            context.PreviewPointer(hit != null && (hit == context.Layer || context.Layer.IsVisualAncestorOf(hit)));
    }

    internal void Register(ElementContext context) => _contexts.Add(context.Element.Id, context);
    internal void Unregister(ElementContext context) => _contexts.Remove(context.Element.Id);

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        Session.Release(this);
        _root.Dispose();
        Child = null;
    }
}
