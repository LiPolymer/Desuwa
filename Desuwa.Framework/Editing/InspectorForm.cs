using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

/// <summary>Layout shared by all instances of a registration. Only the editor and its bindings are per instance.</summary>
public sealed class InspectorForm<T> where T : class {
    readonly List<Func<Mount, Control>> _items = [];
    readonly bool _row;
    internal InspectorForm(bool row = false) => _row = row;

    public void Field(ModelField field, string? label = null) => Field(field.Id, label);

    public void Field(string fieldId, string? label = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldId);
        _items.Add(mount => {
            var field = mount.Fields.FirstOrDefault(f => f.Id == fieldId && f.Setter != null)
                ?? throw new InvalidOperationException($"Unknown inspector field '{typeof(T).Name}.{fieldId}'.");
            var host = FieldHost.Bind((IDrivable)mount.Model, field, mount.Context.Services, label, _row, out var update);
            mount.Updates.Add(update);
            return host;
        });
    }

    public void Row(Action<InspectorForm<T>> build) {
        var row = new InspectorForm<T>(true);
        build(row);
        _items.Add(row.Render);
    }

    public void Group(string title, Action<InspectorForm<T>> build) {
        var group = new InspectorForm<T>();
        build(group);
        _items.Add(mount => new StackPanel {
            Spacing = 6, Children = {
                new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeight.SemiBold }, group.Render(mount)
            }
        });
    }

    /// <summary>For specialized interactions. Tie external subscriptions to context.Lifetime.</summary>
    public void Custom(Func<T, InspectorContext, Control> create) => _items.Add(mount => create(mount.Model, mount.Context));

    sealed record Mount(T Model, InspectorContext Context, IReadOnlyList<ModelField> Fields, List<Action> Updates);

    Control Render(Mount mount) {
        if (!_row) {
            var panel = new StackPanel { Spacing = 6 };
            foreach (var item in _items) panel.Children.Add(item(mount));
            return panel;
        }
        var grid = new Grid { ColumnSpacing = 8 };
        foreach (var item in _items) {
            var child = item(mount);
            Grid.SetColumn(child, grid.Children.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            grid.Children.Add(child);
        }
        return grid;
    }

    internal InspectorMount Create(T model, InspectorContext context, IReadOnlyList<ModelField> fields) {
        var mount = new Mount(model, context, fields, []);
        var view = Render(mount);
        view.DataContext = model;
        return InspectorMount.Observe((IDrivable)model, view, mount.Updates);
    }
}
