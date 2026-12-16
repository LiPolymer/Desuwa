using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Controls;

// Model notifications refresh fields; refreshing a field must never write back to the scene.
internal abstract class ValueInspector<T> : UserControl, IInspector<T> where T : ObservableObject {
    T? _target;
    bool _refreshing;
    protected InspectorContext Context { get; private set; } = null!;
    protected T? Editing => _refreshing || _target == null || Context.Lifetime.IsCancellationRequested ? null : _target;

    public virtual void Mount(T target, InspectorContext context) {
        _target = target;
        Context = context;
        target.PropertyChanged += OnChanged;
        Attach();
        Refresh();
    }

    public void Unmount() {
        if (_target == null)
            return;
        Detach();
        _target.PropertyChanged -= OnChanged;
        _target = null;
        Context = null!;
    }

    protected virtual void Attach() { }
    protected virtual void Detach() { }
    protected abstract void ShowValues(T target);

    void OnChanged(object? sender, PropertyChangedEventArgs args) => Refresh();

    protected void Refresh() {
        if (_target == null || _refreshing)
            return;
        _refreshing = true;
        try {
            ShowValues(_target);
        } finally {
            _refreshing = false;
        }
    }

    protected FANumberBox ValueField(string label, double min, double max, Action<T, double> commit) {
        var field = new FANumberBox {
            Header = label, Minimum = min, Maximum = max, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact
        };
        AutomationProperties.SetName(field, label);
        field.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue >= min && e.NewValue <= max)
                commit(target, e.NewValue);
            Refresh();
        };
        return field;
    }
}
