using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Arrangements;

[Flags]
public enum ScrollAxes {
    None = 0,
    Horizontal = 1,
    Vertical = 2,
    Both = Horizontal | Vertical
}

public abstract partial class Arrangement : ObservableObject, IDrivable {
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public virtual PresentationActivity Activity => PresentationActivity.Static;

    // Only these axes may be measured unbounded in a scrolling container.
    // A dynamic layout raises PropertyChanged for ScrollAxes when its policy changes.
    public virtual ScrollAxes ScrollAxes => ScrollAxes.Both;

    [ObservableProperty] public partial ImmutableList<ValueDriver> Drivers { get; set; } = [];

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
