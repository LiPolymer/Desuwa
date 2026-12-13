using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Container;

public sealed class ContainerElement : Element, IContainer {
    public ContainerElement() => Children = new ElementCollection(this);

    public ElementCollection Children { get; }

    public Arrangement Arrangement {
        get;
        set {
            ArgumentNullException.ThrowIfNull(value);
            SetProperty(ref field, value);
        }
    } = new FreeArrangement();
}
