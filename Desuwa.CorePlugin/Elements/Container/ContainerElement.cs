using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Container;

public enum ContainerOverflow {
    Clip,
    Scroll,
    Visible
}

public sealed partial class ContainerElement : Element, IContainer {
    public ContainerElement() => Children = new ElementCollection(this);

    public ElementCollection Children { get; }

    [ObservableProperty] public partial ContainerOverflow? Overflow { get; set; }

    public ContainerOverflow ResolveOverflow(bool isRoot) =>
        Overflow ?? (isRoot ? ContainerOverflow.Clip : ContainerOverflow.Scroll);

    public Arrangement Arrangement {
        get;
        set {
            ArgumentNullException.ThrowIfNull(value);
            SetProperty(ref field, value);
        }
    } = new FreeArrangement();
}
