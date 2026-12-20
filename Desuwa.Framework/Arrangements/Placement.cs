using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Arrangements;

public abstract partial class Placement : ObservableObject, IDrivable {
    public virtual PresentationActivity Activity => PresentationActivity.Static;
    [ObservableProperty] public partial ImmutableList<ValueDriver> Drivers { get; set; } = [];
}
