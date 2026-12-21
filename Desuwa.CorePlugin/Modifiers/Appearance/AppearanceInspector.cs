using Desuwa.Framework.Editing;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Modifiers;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal abstract class AppearanceInspector<T> : ValueInspector<T> where T : Modifier {
    protected ScrubNumber Number(string label, Action<T, double> commit, double maximum = AppearanceModifiers.MaxDip, double minimum = 0) =>
        ScrubField(label, minimum, maximum, commit, showFill: false);
}
