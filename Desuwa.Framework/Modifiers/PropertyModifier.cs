using Desuwa.Framework.Properties;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Modifiers;

public abstract class PropertyModifier : Modifier {
    public PropertySet Properties { get; }

    protected PropertyModifier() => Properties = new PropertySet(key => OnPropertyChanged(key));

    public override PresentationActivity Activity =>
        Properties.HasBindings ? PresentationActivity.OnChange : PresentationActivity.Static;
}
