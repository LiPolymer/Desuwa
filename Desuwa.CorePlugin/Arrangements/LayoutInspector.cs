using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Arrangements;

internal abstract class LayoutInspector<T> : ValueInspector<T> where T : ObservableObject {
    protected FANumberBox SpacingField(Action<T, double> commit) =>
        Number("间距（DIP）", 0, Layouts.MaxSpacing, commit);

    protected FANumberBox Integer(string label, int maximum, Action<T, int> commit) =>
        Number(label, 1, maximum, (target, value) => {
            if (Math.Truncate(value) == value)
                commit(target, (int)value);
        });

    protected FANumberBox Number(string label, double min, double max, Action<T, double> commit) =>
        ValueField(label, min, max, commit);
}
