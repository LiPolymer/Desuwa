using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Runtime;

/// <summary>Optional capture readiness for views that load their visual content asynchronously.</summary>
public interface IFrameReadiness {
    /// <summary>True when the view can draw content rather than a loading placeholder, or has no source.</summary>
    bool HasFrame { get; }
}

public interface IElementView<in TElement> where TElement : Element {
    void Mount(TElement element, ElementContext context);
    void Unmount();
}
