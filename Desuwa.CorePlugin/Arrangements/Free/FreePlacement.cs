using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed partial class FreePlacement : Placement {
    internal const double MinDimension = 1;
    internal const double MaxDimension = 16384;

    [ObservableProperty] public partial double X { get; set; }
    [ObservableProperty] public partial double Y { get; set; }
    [ObservableProperty] public partial double? Width { get; set; }
    [ObservableProperty] public partial double? Height { get; set; }

    internal FreeSlot Slot {
        get => new(Position, Width, Height);
        set {
            Position = value.Position;
            Width = value.Width;
            Height = value.Height;
        }
    }

    internal Point Position {
        get => new(X, Y);
        set {
            X = value.X;
            Y = value.Y;
        }
    }
}

internal readonly record struct FreeSlot(Point Position, double? Width, double? Height) {
    internal void Apply(ElementHost child) {
        Canvas.SetLeft(child, Position.X);
        Canvas.SetTop(child, Position.Y);
        child.Width = Width ?? double.NaN;
        child.Height = Height ?? double.NaN;
    }
}
