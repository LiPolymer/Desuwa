using Desuwa.Framework.Editing;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;

namespace Desuwa.CorePlugin.Arrangements;

internal abstract class LayoutInspector<T> : ValueInspector<T> where T : ObservableObject {
    protected ScrubNumber SpacingField(string label, Action<T, double> commit) =>
        ScrubField(label, 0, Layouts.MaxSpacing, commit, showFill: false);

    protected ScrubNumber Integer(string label, int maximum, Action<T, int> commit) {
        var field = ScrubField(label, 1, maximum, (target, value) => commit(target, (int)value), showFill: false);
        field.InputDigits = 0;
        return field;
    }
}
