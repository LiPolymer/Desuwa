using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed partial class FreePlacement : Placement {
    [ObservableProperty] public partial double X { get; set; }
    [ObservableProperty] public partial double Y { get; set; }
}
