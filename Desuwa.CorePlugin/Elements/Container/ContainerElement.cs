using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Container;

public sealed partial class ContainerElement : Element, IContainer {
    public ContainerElement() => Children = new ElementCollection(this);

    public ElementCollection Children { get; }
    [ObservableProperty] public partial int Width { get; set; } = 448;
    [ObservableProperty] public partial int Height { get; set; } = 320;

    public Arrangement Arrangement {
        get;
        set {
            ArgumentNullException.ThrowIfNull(value);
            SetProperty(ref field, value);
        }
    } = new FreeArrangement();
}
