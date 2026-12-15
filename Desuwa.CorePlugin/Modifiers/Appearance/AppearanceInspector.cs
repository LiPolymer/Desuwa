using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Modifiers;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal abstract class AppearanceInspector<T> : ValueInspector<T> where T : Modifier {
    protected FANumberBox Number(string label, Action<T, double> commit, double maximum = AppearanceModifiers.MaxDip, double minimum = 0) =>
        ValueField(label, minimum, maximum, commit);
}
