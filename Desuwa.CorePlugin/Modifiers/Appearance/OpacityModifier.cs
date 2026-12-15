using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed class OpacityModifier : PropertyModifier {
    public NumberProperty Opacity { get; }

    public OpacityModifier() =>
        Opacity = Properties.Percent("opacity", "不透明度", 1, slider: true);
}

internal sealed class OpacityRuntime : PropertyLayer<OpacityModifier> {
    protected override void Apply(OpacityModifier model, PropertyFrame frame) => Opacity = frame[model.Opacity];
}
