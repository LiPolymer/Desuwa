using Avalonia.Controls;
using System.ComponentModel;
using Avalonia.Layout;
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

    internal static InspectorMount CreateFields(IDrivable model, IReadOnlyList<ModelField> fields, bool explicitSelection = false) {
        var panel = new StackPanel { Spacing = 6, DataContext = model };
        var updates = new List<Action>();
        bool refreshing = false;
        foreach (var field in fields) {
            if (!explicitSelection && !field.ShowInInspector) continue;
            var current = field.Read(model);
            Action<DriverValue> refresh = null!;
            var editor = FieldEditor.Create(field, current, Write, field.Slot, out refresh);
            void Write(DriverValue value, bool _) {
                if (refreshing || value == current || !field.Accepts(value)) return;
                // Synchronous notifications must see the value already displayed by the editor.
                current = value;
                field.Write(model, value);
                // A coercing setter can keep the old value without notifying.
                var actual = field.Read(model);
                if (actual == current) return;
                refreshing = true;
                try { refresh(current = actual); }
                finally { refreshing = false; }
            }
            editor.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (field.Drivable) editor = new DriverField(field.Id, editor);
            Grid.SetColumn(editor, 1);
            var row = new Grid {
                ColumnDefinitions = new ColumnDefinitions("88,*"), ColumnSpacing = 8,
                IsVisible = field.Visible?.Invoke(model) != false,
                Children = { new TextBlock { Text = field.Label, VerticalAlignment = VerticalAlignment.Center }, editor }
            };
            panel.Children.Add(row);
            updates.Add(() => {
                if (field.Visible != null) row.IsVisible = field.Visible(model);
                var value = field.Read(model);
                if (value != current || value.Kind == DriverValueKind.Color)
                    refresh(current = value);
            });
        }
        var observable = (INotifyPropertyChanged)model;
        void Changed(object? sender, PropertyChangedEventArgs e) {
            refreshing = true;
            try { foreach (var update in updates) update(); }
            finally { refreshing = false; }
        }
        observable.PropertyChanged += Changed;
        return new InspectorMount(panel) { _unmount = () => observable.PropertyChanged -= Changed };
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
