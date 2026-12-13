using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Elements;

public abstract partial class Element : ObservableObject {
    protected Element() => Modifiers = new ModifierCollection(this);

    public Guid Id { get; internal set; } = Guid.NewGuid();
    public IContainer? Parent { get; internal set; }
    public ModifierCollection Modifiers { get; }
    internal bool IsDocumentRoot { get; set; }

    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsEnabled { get; set; } = true;
    [ObservableProperty] public partial bool IsLocked { get; set; }
}
