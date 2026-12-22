using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Elements;

public abstract partial class Element : ObservableObject, IDrivable {
    protected Element() => Modifiers = new ModifierCollection(this);

    public Guid Id { get; internal set; } = Guid.NewGuid();
    public IContainer? Parent { get; internal set; }
    public ModifierCollection Modifiers { get; }
    public virtual PresentationActivity Activity => PresentationActivity.Static;
    internal bool IsDocumentRoot { get; set; }

    public bool IsEffectivelyLocked() {
        for (Element? current = this; current != null; current = current.Parent as Element) {
            if (current.IsLocked)
                return true;
        }
        return false;
    }

    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsEnabled { get; set; } = true;
    [ObservableProperty] public partial bool IsLocked { get; set; }
    [ObservableProperty] public partial ImmutableList<ValueDriver> Drivers { get; set; } = [];
}
