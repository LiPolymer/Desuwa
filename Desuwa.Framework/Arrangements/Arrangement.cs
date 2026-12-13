using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Arrangements;

public abstract class Arrangement : ObservableObject {
    public Guid Id { get; internal set; } = Guid.NewGuid();
    internal virtual Placement? CreatePlacement() => null;
}

public abstract class Arrangement<TPlacement> : Arrangement where TPlacement : Placement, new() {
    internal sealed override Placement CreatePlacement() => new TPlacement();

    public TPlacement GetPlacement(Element child) {
        ArgumentNullException.ThrowIfNull(child);
        if (child.Parent is not { } parent || !ReferenceEquals(parent.Arrangement, this))
            throw new InvalidOperationException("The child's parent must be using this arrangement.");
        return (TPlacement)parent.Children.GetPlacement(child.Id, this);
    }
}
