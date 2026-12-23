using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Modifiers;

public abstract partial class Modifier : ModelNode {
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Element? Owner { get; internal set; }
    public virtual PresentationActivity Activity => PresentationActivity.Static;

    [ObservableProperty] public partial bool IsEnabled { get; set; } = true;
}
