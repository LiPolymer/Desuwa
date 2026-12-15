using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Expressions;

namespace Desuwa.Framework.Editing;

/// <summary>Author named values without selecting a particular element.</summary>
public sealed class SceneVariablesPanel : StackPanel {
    readonly SceneExpressions _scope;
    readonly WrapPanel _variables = new() { ItemSpacing = 6, LineSpacing = 4 };
    readonly ContentControl _detail = new();
    IDisposable? _valueSubscription;
    Guid _selected;

    public SceneVariablesPanel(SceneExpressions scope) {
        _scope = scope;
        Width = 368;
        Spacing = 8;
        var addNumber = new Button { Content = "+ 数值", Padding = new Thickness(8, 4) };
        var addText = new Button { Content = "+ 文本", Padding = new Thickness(8, 4) };
        addNumber.Click += (_, _) => Open(Guid.NewGuid(), ExpressionType.Number);
        addText.Click += (_, _) => Open(Guid.NewGuid(), ExpressionType.Text);
        var heading = new DockPanel { LastChildFill = true };
        var tools = new StackPanel { Spacing = 6, Orientation = Orientation.Horizontal, Children = { addNumber, addText } };
        DockPanel.SetDock(tools, Dock.Right);
        heading.Children.Add(tools);
        heading.Children.Add(new TextBlock { Text = "场景变量", FontWeight = FontWeight.SemiBold,
            FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        Children.Add(heading);
        Children.Add(new ScrollViewer { MaxHeight = 83, Content = _variables });
        Children.Add(new Separator());
        Children.Add(_detail);
        AttachedToVisualTree += (_, _) => _scope.DefinitionsChanged += RebuildList;
        DetachedFromVisualTree += (_, _) => {
            _scope.DefinitionsChanged -= RebuildList;
            _valueSubscription?.Dispose();
            _valueSubscription = null;
        };
        RebuildList();
        _detail.Content = new TextBlock {
            Text = "选择变量查看或编辑，或添加一个让多处属性共用的值。",
            Opacity = .75, TextWrapping = TextWrapping.Wrap, FontSize = 12
        };
    }

    void RebuildList() {
        _variables.Children.Clear();
        foreach (var variable in _scope.Variables) {
            var button = new Button { Content = variable.Name, Padding = new Thickness(9, 4) };
            if (variable.Id == _selected) {
                button.Classes.Add("accent");
            }
            ToolTip.SetTip(button, variable.Body.Type == ExpressionType.Number ? "数值" : "文本");
            AutomationProperties.SetName(button, $"变量 {variable.Name}");
            button.Click += (_, _) => Open(variable.Id, variable.Body.Type);
            _variables.Children.Add(button);
        }
    }

    void Open(Guid id, ExpressionType type) {
        _valueSubscription?.Dispose();
        _valueSubscription = null;
        var variable = _scope.Find(id);
        _selected = id;
        RebuildList();
        var read = new VariableUse(id, type);
        var name = new TextBox { Text = variable?.Name, PlaceholderText = "变量名（例如 夜色）" };
        AutomationProperties.SetName(name, "变量名");
        var typeLabel = new TextBlock { Text = type == ExpressionType.Number ? "数值" : "文本", Opacity = .7,
            VerticalAlignment = VerticalAlignment.Center };
        var label = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
            Children = { name, typeLabel } };
        Grid.SetColumn(typeLabel, 1);
        var sample = new TextBlock { Opacity = .8, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        void ShowSample() => sample.Text = $"当前值 · {_scope.Describe(read)}";
        ShowSample();
        sample.IsVisible = variable != null;
        if (variable != null)
            _valueSubscription = _scope.Observe(read, ShowSample);
        var editor = new ExpressionEditor(_scope, type, variable?.Body, body => {
            var error = _scope.SaveVariable(id, name.Text?.Trim() ?? "", body);
            if (error == null)
                Open(id, type);
            return error;
        });
        var formula = new StackPanel { Spacing = 8, Children = { label, editor, sample } };
        var panel = new StackPanel { Spacing = 8, Children = { formula } };
        if (variable != null && DayCurveTarget.HasVisualArgument(variable.Body)) {
            var graph = new ContentControl();
            var toggle = new Button { Content = "打开曲线编辑器" };
            toggle.Click += (_, _) => {
                if (graph.Content != null) {
                    graph.Content = null;
                    formula.IsVisible = true;
                    toggle.Content = "打开曲线编辑器";
                } else {
                    var target = DayCurveTarget.ForVariable(variable, _scope, editor.Refresh);
                    graph.Content = new DayCurvePanel(target, _scope.Day);
                    formula.IsVisible = false;
                    toggle.Content = "返回表达式";
                }
            };
            // Don't let a graphical edit silently replace a pending text edit.
            void SyncEditor() {
                var current = _scope.Find(id)!.Body;
                toggle.IsEnabled = editor.Input.Text == ExpressionLanguage.Print(current, _scope);
            }
            editor.Input.TextChanged += (_, _) => SyncEditor();
            ToolTip.SetTip(toggle, "先应用文本改动，再编辑曲线参数");
            panel.Children.Add(toggle);
            panel.Children.Add(graph);
        }
        _detail.Content = panel;
        if (variable == null)
            Dispatcher.UIThread.Post(() => name.Focus());
    }
}
