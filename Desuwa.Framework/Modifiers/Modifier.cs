using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Modifiers;

public abstract partial class Modifier : ObservableObject, IDrivable {
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Element? Owner { get; internal set; }
    public virtual PresentationActivity Activity => PresentationActivity.Static;

    [ObservableProperty] public partial bool IsEnabled { get; set; } = true;
    [ObservableProperty] public partial ImmutableList<ValueDriver> Drivers { get; set; } = [];
}
