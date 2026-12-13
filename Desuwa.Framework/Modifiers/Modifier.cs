using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Modifiers;

public abstract partial class Modifier : ObservableObject {
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Element? Owner { get; internal set; }

    [ObservableProperty] public partial bool IsEnabled { get; set; } = true;
}
