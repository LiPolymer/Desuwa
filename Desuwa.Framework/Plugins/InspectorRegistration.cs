using Avalonia.Controls;
using System.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;

namespace Desuwa.Framework.Plugins;

public sealed class InspectorRegistration {
    readonly Func<IReadOnlyList<object>, InspectorContext, InspectorMount> _mount;
    public string? Title { get; }

    internal InspectorRegistration(string? title, Func<IReadOnlyList<object>, InspectorContext, InspectorMount> mount) {
        Title = title;
        _mount = mount;
    }

    public InspectorMount Mount(IReadOnlyList<object> targets, InspectorContext context) => _mount(targets, context);
}

public sealed class InspectorMount : IDisposable {
    Action? _unmount;
    public Control View { get; }

    InspectorMount(Control view) => View = view;

    internal static InspectorMount CreateFields(IDrivable model, IReadOnlyList<ModelField> fields, IServiceProvider services, bool explicitSelection = false) {
        var panel = new StackPanel { Spacing = 6, DataContext = model };
        var updates = new List<Action>();
        foreach (var field in fields) {
            if (!explicitSelection && !field.ShowInInspector) continue;
            panel.Children.Add(FieldHost.Bind(model, field, services, null, false, out var update));
            updates.Add(update);
        }
        return Observe(model, panel, updates);
    }

    internal static InspectorMount Observe(IDrivable model, Control view, List<Action> updates) {
        if (updates.Count == 0) return new InspectorMount(view);
        var observable = (INotifyPropertyChanged)model;
        void Changed(object? sender, PropertyChangedEventArgs e) {
            foreach (var update in updates) update();
        }
        observable.PropertyChanged += Changed;
        return new InspectorMount(view) { _unmount = () => observable.PropertyChanged -= Changed };
    }

    internal static InspectorMount Create<T, TControl>(T target, InspectorContext context) where TControl : Control, new() {
        var view = new TControl { DataContext = target };
        var mount = new InspectorMount(view);
        if (view is IInspector<T> inspector) {
            mount._unmount = inspector.Unmount;
            try {
                inspector.Mount(target, context);
            } catch {
                mount.Dispose();
                throw;
            }
        }
        return mount;
    }

    public void Dispose() => Interlocked.Exchange(ref _unmount, null)?.Invoke();
}
