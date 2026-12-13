using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Runtime;

public interface IElementView<in TElement> where TElement : Element {
    void Mount(TElement element, ElementContext context);
    void Unmount();
}
