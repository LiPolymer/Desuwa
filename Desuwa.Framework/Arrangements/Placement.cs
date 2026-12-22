using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Arrangements;

public abstract partial class Placement : ObservableObject, IDrivable {
    public virtual PresentationActivity Activity => PresentationActivity.Static;
    public DriverStackCollection Drivers { get; } = new();
}
