using Avalonia;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public abstract class InspectorContext {
    public abstract IReadOnlyList<Element> Selection { get; }
    public abstract IServiceProvider Services { get; }
    public abstract CancellationToken Lifetime { get; }
    public abstract bool IsFocused { get; }
    public abstract void Focus();

    // The last canvas the user interacted with, not the monitor containing the tool window.
    public abstract IReadOnlyList<ElementHost> SelectedHosts { get; }
    public abstract Size OverlaySize { get; }
    public abstract Matrix ParentToOverlay { get; }
    public abstract event Action? PreviewChanged;
    public abstract bool IsPreviewing { get; }
}
