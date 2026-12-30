using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Prefabs;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

public partial class ModifierCard : UserControl, IDisposable {
    readonly ModifierStack _stack = null!;
    readonly PrefabInspectorSection? _prefab;
    string? _title;
    Guid? _iconPrefabId;
    readonly InspectorSection _section = null!;
    internal Modifier Model { get; } = null!;

    public ModifierCard() => InitializeComponent();

    internal ModifierCard(ModifierStack stack, Modifier model, bool expanded) : this() {
        _stack = stack;
        Model = model;
        var entry = stack.Registry[model];
        var inspector = model is PrefabModifier ? null : entry.GetInspector(false);
        _section = new InspectorSection(stack.Workspace, stack.Selection, inspector, [model], null, this);
        _section.AttachHeaderButton(TitleRow);
        if (model is PrefabModifier instance)
            _prefab = new PrefabInspectorSection(instance, stack.Workspace, stack.Surface, stack.Scoped, stack.Actions, stack.Window.HostWindow, stack);
        Body.Child = (Control?)_prefab ?? _section.View ?? new TextBlock { Text = "无可编辑参数", Opacity = 0.75, FontSize = 12 };
        Body.IsVisible = expanded && (inspector != null || _prefab != null);
        Heading.Child = InspectorSection.Disclosure("", Body, entry.Catalog?.IconFactory?.Invoke());
        if (_prefab != null) ((InspectorDisclosure)Heading.Child!).MarkPrefab();
        EnableSwitch.IsCheckedChanged += OnEnableChanged;
        MoreButton.Flyout = CreateMenu();
        Selected.Click += (_, _) => stack.SelectMember(model, shift: false);
        Selected.AddHandler(PointerPressedEvent, (_, e) => {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            stack.SelectMember(model, shift: true);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Heading.AddHandler(PointerPressedEvent, (_, e) => {
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) == 0 ||
                !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            stack.SelectMember(model, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    internal void SetSelection(bool selecting, bool selected) {
        Selected.IsVisible = selecting;
        MoreButton.IsVisible = !selecting;
        Selected.IsChecked = Highlight.IsVisible = selected;
    }

    internal void Refresh() {
        if (Model is PrefabModifier link && _iconPrefabId != link.PrefabId) {
            _iconPrefabId = link.PrefabId;
            ((InspectorDisclosure)Heading.Child!).SetIcon(_stack.Registry.CatalogFor(link)?.IconFactory?.Invoke()
                ?? new FluentIcon { Icon = Icon.Layer, FontSize = 16 });
        }
        var title = Model is PrefabModifier prefab
            ? _stack.Scoped?.Describe(prefab.PrefabId) is { Kind: PrefabKind.Modifier } info ? info.Name : "缺失修饰器预置"
            : _stack.Registry.ModifierName(Model);
        if (_title != title) {
            _title = title;
            ((InspectorDisclosure)Heading.Child!).SetTitle(title);
            AutomationProperties.SetName(this, title);
            AutomationProperties.SetName(EnableSwitch, $"启用{title}");
            AutomationProperties.SetName(MoreButton, $"{title}的更多操作");
            AutomationProperties.SetName(Selected, $"选择{title}");
        }
        if (MoreButton.Flyout!.IsOpen)
            MoreButton.Flyout.Hide();
        var issue = _stack.Issue(Model);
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
        if (enabled && _stack.Issue(Model) != null) {
            Refresh();
            return;
        }
        _stack.Workspace.Checkpoint();
        Model.IsEnabled = enabled;
        _stack.Workspace.Checkpoint();
    }

    FAMenuFlyout CreateMenu() {
        var menu = new FAMenuFlyout();
        if (Model is not PrefabModifier) {
            var ponders = _stack.Registry[Model].Ponders;
            if (ponders.Count > 0) {
                for (int i = 0; i < ponders.Count; i++) {
                    var ponder = ponders[i];
                    var item = new FAMenuFlyoutItem {
                        Text = ponders.Count == 1 ? "寻思" : $"寻思：{ponder.Title}",
                        IconSource = new FluentIconSource { Icon = Icon.Lightbulb }
                    };
                    item.Click += (_, _) => {
                        menu.Hide();
                        _stack.Window.OpenPonder(ponder, _stack.Registry, _stack.Surface.Services);
                    };
                    menu.Items.Add(item);
                }
                menu.Items.Add(new FAMenuFlyoutSeparator());
            }
        }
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
        var duplicate = Add("复制", index => _stack.Insert(Model, index + 1));
        var up = Add("上移", index => _stack.Move(index, index - 1));
        var down = Add("下移", index => _stack.Move(index, index + 1));
        FAMenuFlyoutItem? unpack = null;
        if (_stack.CanLink) {
            menu.Items.Add(new FAMenuFlyoutSeparator());
            if (Model is PrefabModifier prefab) {
                var edit = Add("编辑预置", index => _ = _stack.EditPrefabAsync(prefab));
                var apply = Add("将覆盖写入预置…", index => _ = _stack.ApplyDefaultsAsync(prefab));
                var copy = Add("另存并切换…", index => _ = _stack.CopyAndSwitchAsync(prefab));
                menu.Opening += (_, _) => {
                    var info = _stack.Scoped!.Describe(prefab.PrefabId);
                    edit.IsVisible = apply.IsVisible = info is { IsReadOnly: false, Kind: PrefabKind.Modifier };
                    apply.IsEnabled = prefab.Overrides.Count > 0;
                    copy.IsVisible = info?.Source == PrefabSource.Plugin;
                };
                unpack = Add("解包修饰器预置", index => _ = _stack.UnpackAsync(prefab));
            } else
                Add("保存为修饰器预置…", index => _ = _stack.SavePrefabAsync([Model]));
        }
        menu.Items.Add(new FAMenuFlyoutSeparator());
        Add("删除", index => _stack.Workspace.EditStructure(() => _stack.Element.Modifiers.RemoveAt(index)));
        menu.Opening += (_, _) => {
            int index = _stack.Element.Modifiers.IndexOf(Model);
            if (unpack != null)
                unpack.IsEnabled = _stack.Scoped?.Describe(((PrefabModifier)Model).PrefabId)?.Kind == PrefabKind.Modifier;
            var issue = _stack.Issue(Model, adding: true);
            duplicate.IsEnabled = issue == null;
            duplicate.Text = issue == null ? "复制" : $"复制（{issue.TrimEnd('。')}）";
            up.IsEnabled = index > 0;
            down.IsEnabled = index < _stack.Element.Modifiers.Count - 1;
        };
        return menu;
    }

    void OnGripPressed(object? sender, PointerPressedEventArgs e) => _stack.BeginDrag(this, e);

    internal void SetExpanded(bool expanded) {
        if (Body.IsVisible == expanded) return;
        if ((_section.View != null || _prefab != null) && Heading.Child is InspectorDisclosure heading)
            heading.Expand();
    }

    internal void SyncEnabled() {
        if (EnableSwitch.IsChecked != Model.IsEnabled)
            Refresh();
    }

    internal void Locate(Desuwa.Framework.Scene.ParameterSource source) {
        if (!Body.IsVisible && (_section.View != null || _prefab != null) && Heading.Child is InspectorDisclosure heading)
            heading.Expand();
        if (_prefab != null) _prefab.Locate(source);
        else _section.Locate(source);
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
        _prefab?.Dispose();
        _section.Dispose();
    }
}
