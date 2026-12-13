using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal abstract class AppearanceInspector<T> : UserControl, IInspector<T> where T : Modifier {
    T? _target;
    bool _refreshing;
    protected T? Editing => _refreshing ? null : _target;

    public virtual void Mount(T target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((T)sender!);

    void Refresh(T target) {
        _refreshing = true;
        try {
            ShowValues(target);
        } finally {
            _refreshing = false;
        }
    }

    protected abstract void ShowValues(T target);

    protected FANumberBox Number(string label, Action<T, double> commit, double maximum = AppearanceModifiers.MaxDip, double minimum = 0) {
        var box = new FANumberBox {
            Header = label, Minimum = minimum, Maximum = maximum,
            SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact
        };
        AutomationProperties.SetName(box, label);
        box.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            // FANumberBox commits on Enter, focus loss or spin; an empty field commits NaN.
            if (e.NewValue >= minimum && e.NewValue <= maximum)
                commit(target, e.NewValue);
            else
                Refresh(target);
        };
        return box;
    }
}
