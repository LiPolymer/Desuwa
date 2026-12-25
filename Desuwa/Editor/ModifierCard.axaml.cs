using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

public partial class ModifierCard : UserControl, IDisposable {
    readonly ModifierStack _stack = null!;
    readonly ModifierRegistration _entry = null!;
    readonly InspectorSection _section = null!;
    internal Modifier Model { get; } = null!;

    public ModifierCard() => InitializeComponent();

    internal ModifierCard(ModifierStack stack, Modifier model, bool expanded) : this() {
        _stack = stack;
        Model = model;
        _entry = stack.Registry[model];
        var title = stack.Registry.ModifierName(model);
        var inspector = _entry.GetInspector(false);
        _section = new InspectorSection(stack.Workspace, stack.Selection, inspector, [model], null, this);
        _section.AttachHeaderButton(TitleRow);
        Body.Child = _section.View ?? new TextBlock { Text = "无可编辑参数", Opacity = 0.75, FontSize = 12 };
        Body.IsVisible = expanded && inspector != null;
        Heading.Child = InspectorSection.Disclosure(title, Body, _entry.Catalog?.IconFactory?.Invoke());
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetName(EnableSwitch, $"启用{title}");
        AutomationProperties.SetName(MoreButton, $"{title}的更多操作");
        EnableSwitch.IsCheckedChanged += OnEnableChanged;
        MoreButton.Flyout = CreateMenu();
    }

    internal void Refresh() {
        var issue = _stack.Registry.ModifierIssue(_stack.Element, _entry, Model);
        Issue.Text = issue;
        Issue.IsVisible = issue != null;
        // A conflicting item from a saved scene can still be turned off or deleted.
        EnableSwitch.IsEnabled = Model.IsEnabled || issue == null;
        EnableSwitch.IsChecked = Model.IsEnabled;
        Heading.Opacity = Model.IsEnabled && issue == null ? 1 : 0.65;
    }

    void OnEnableChanged(object? sender, RoutedEventArgs e) {
        bool enabled = EnableSwitch.IsChecked == true;
        if (enabled == Model.IsEnabled)
            return;
        if (!enabled || _stack.Registry.ModifierIssue(_stack.Element, _entry, Model) == null)
            Model.IsEnabled = enabled;
        else
            Refresh();
    }

    FAMenuFlyout CreateMenu() {
        var menu = new FAMenuFlyout();
        FAMenuFlyoutItem Add(string title, Action<int> action) {
            var item = new FAMenuFlyoutItem { Text = title };
            item.Click += (_, _) => {
                menu.Hide();
                int index = _stack.Element.Modifiers.IndexOf(Model);
                if (index >= 0)
                    action(index);
            };
            menu.Items.Add(item);
            return item;
        }
        var duplicate = Add("复制", index => _stack.Insert(_entry, index + 1, Model));
        var up = Add("上移", index => _stack.Move(index, index - 1));
        var down = Add("下移", index => _stack.Move(index, index + 1));
        menu.Items.Add(new FAMenuFlyoutSeparator());
        Add("删除", index => _stack.Workspace.EditStructure(() => _stack.Element.Modifiers.RemoveAt(index)));
        menu.Opening += (_, _) => {
            int index = _stack.Element.Modifiers.IndexOf(Model);
            var issue = _stack.Registry.ModifierIssue(_stack.Element, _entry);
            duplicate.IsEnabled = issue == null;
            duplicate.Text = issue == null ? "复制" : $"复制（{issue.TrimEnd('。')}）";
            up.IsEnabled = index > 0;
            down.IsEnabled = index < _stack.Element.Modifiers.Count - 1;
        };
        return menu;
    }

    void OnGripPressed(object? sender, PointerPressedEventArgs e) => _stack.BeginDrag(this, e);

    internal void Locate(Desuwa.Framework.Scene.ParameterSource source) {
        if (!Body.IsVisible && _section.View != null && Heading.Child is InspectorDisclosure heading)
            heading.Expand();
        _section.Locate(source);
    }

    internal void Reveal(double viewportHeight) {
        if (_section.Lifetime.IsCancellationRequested)
            return;
        _section.Focus();
        this.BringIntoView(new Rect(0, 0, Bounds.Width, Math.Min(Bounds.Height, viewportHeight)));
    }

    public void Dispose() {
        MoreButton.Flyout?.Hide();
        EnableSwitch.IsCheckedChanged -= OnEnableChanged;
        _section.Dispose();
    }
}
