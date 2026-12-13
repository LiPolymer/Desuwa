using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed partial class FreePlacement : Placement {
    [ObservableProperty] public partial double X { get; set; }
    [ObservableProperty] public partial double Y { get; set; }

    internal Point Position {
        get => new(X, Y);
        set {
            X = value.X;
            Y = value.Y;
        }
    }
}
