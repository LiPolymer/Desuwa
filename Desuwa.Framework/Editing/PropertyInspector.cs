using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Editing;

// Override Build to arrange the same fields in a custom panel. Subscriptions,
// preview updates and field lifetimes stay with the framework.
public class PropertyInspector<T> : UserControl, IInspector<T> where T : PropertyModifier {
    readonly List<NumberEditor> _numbers = [];
    readonly List<(ToggleProperty Property, CheckBox Box)> _toggles = [];
    T _model = null!;
    SceneExpressions _scope = null!;
    DayProgress _day = null!;
    bool _refreshing;

    public void Mount(T target, InspectorContext context) {
        _model = target;
        _scope = context.SelectedHosts[0].Context.Expressions;
        _day = _scope.Day;
        Content = Build(target);
        target.PropertyChanged += OnChanged;
        _day.Changed += Refresh;
        Refresh();
    }

    public void Unmount() {
        _model.PropertyChanged -= OnChanged;
        _day.Changed -= Refresh;
        foreach (var number in _numbers)
            number.Close();
    }

    protected virtual Control Build(T model) {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var property in model.Properties.Fields)
            panel.Children.Add(property is NumberProperty number ? Number(number) : Toggle((ToggleProperty)property));
        return panel;
    }

    protected Control Number(NumberProperty property, Action<PropertyFrame, double>? afterEdit = null) {
        var editor = new NumberEditor(property, _scope, afterEdit);
        _numbers.Add(editor);
        return editor;
    }

    protected CheckBox Toggle(ToggleProperty property) {
        var box = new CheckBox { Content = property.Label };
        box.IsCheckedChanged += (_, _) => {
            if (!_refreshing)
                property.Value = box.IsChecked == true;
        };
        _toggles.Add((property, box));
        return box;
    }

    protected virtual void RefreshCustom(T model, PropertyFrame frame) { }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh();
    void Refresh() {
        _refreshing = true;
        foreach (var number in _numbers)
            number.Refresh();
        foreach (var (property, box) in _toggles)
            box.IsChecked = property.Value;
        RefreshCustom(_model, _scope.Frame);
        _refreshing = false;
    }
}
