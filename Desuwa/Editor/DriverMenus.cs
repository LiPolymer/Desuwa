using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using FluentAvalonia.UI.Controls;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    static void AddCommand(FAMenuFlyout menu, string label, Action action, bool enabled = true) {
        var item = new FAMenuFlyoutItem { Text = label, IsEnabled = enabled };
        item.Click += (_, _) => { menu.Hide(); action(); };
        menu.Items.Add(item);
    }

    internal bool Locate(Desuwa.Framework.Scene.ParameterSource source) {
        foreach (var slot in _slots) {
            if (source.Model == _model && source.Field?.Id == slot.Id) {
                this.BringIntoView();
                Focus(NavigationMethod.Tab);
                return true;
            }
            if (source.Model is not Driver driver || !DriverTree.Walk(_model.Drivers.Get(slot.Id)).Contains(driver)) continue;
            OpenStack(slot, driver.Id);
            if (_locations.TryGetValue(driver.Id, out var location)) {
                Reveal(location.Parent);
                RefreshStack();
            }
            return true;
        }
        return false;
    }

    void OnFieldContext(object? sender, ContextRequestedEventArgs e) {
        if (_slots.Count != 1 || _section?.CanPublish(_model, _slots[0].Id) != true) return;
        e.Handled = true;
        PropertyMenu(e.TryGetPosition(this, out _));
    }

    void PropertyMenu(bool pointer, DriverSlot? selected = null) {
        var menu = new FAMenuFlyout();
        if (selected == null && _slots.Count > 1) {
            foreach (var choice in _slots)
                AddCommand(menu, choice.Label, () => PropertyMenu(false, choice));
        } else {
            var slot = selected ?? _slots[0];
            var bound = HasLayers(slot);
            AddCommand(menu, "添加驱动器…", () => {
                if (Embedded) {
                    OpenStack(slot);
                    if (_stackSlot == slot) ShowStackPicker(default);
                } else {
                    ShowPicker(slot);
                    _flyout.ShowAt(this);
                }
            });
            AddCommand(menu, "打开驱动器堆栈", () => OpenStack(slot));
            if (_workspace.CanShowBlocks && _section?.ParameterVariables == null)
                AddCommand(menu, "在场景积木中定位", () => _workspace.ShowBlocks(_model, slot.Id));
            if (!Embedded && (_model is SceneVariable || _section?.CanPublish(_model, slot.Id) == true))
                AddCommand(menu, "公开参数或定位", () => _workspace.ShowParameters(_model, slot.Id));
            menu.Items.Add(new FAMenuFlyoutSeparator());
            AddCommand(menu, "复制堆栈", () => _clipboard = DriverTree.Copy(_model.Drivers.Get(slot.Id), _surface.Registry), bound);
            AddCommand(menu, "粘贴到末尾", () => {
                if (!CanPaste(default, slot)) return;
                var stack = _model.Drivers.For(slot.Id);
                stack.Operations = stack.Operations.AddRange(DriverTree.Copy(_clipboard, _surface.Registry));
            }, CanPaste(default, slot));
            if (_section?.ParameterVariables == null && _model is not SceneVariable && slot.ReadBase != null)
                AddCommand(menu, bound ? "提取为变量…" : "新建变量并绑定…", () => {
                    OpenStack(slot);
                    if (_stackSlot == slot) BeginExtract(_stack!.Footer, slot);
                }, CanExtract(slot));
            var paused = _stackSlot == slot && _stack?.Pause.IsChecked == true;
            AddCommand(menu, paused ? "恢复驱动预览" : "旁路预览", () => {
                OpenStack(slot);
                if (_stackSlot == slot) _stack!.Pause.IsChecked = !paused;
            }, bound);
            menu.Items.Add(new FAMenuFlyoutSeparator());
            AddCommand(menu, "清空驱动器", () => _model.Drivers.For(slot.Id).Operations = [], bound);
        }
        menu.ShowAt(this, pointer);
    }

    void TreeMenu(Guid id, bool pointer, Control? anchor = null) {
        var window = _stack!;
        if (!_selection.Contains(id)) {
            SelectOnly(id);
            RefreshStack();
        }
        var menu = new FAMenuFlyout();
        var d = At(id);
        var loc = _locations[id];
        var single = _selection.Count == 1;
        if (single) {
            AddCommand(menu, "重命名", () => Rename(id));
            if (!Embedded && _section?.ParameterVariables == null && (d.GetFields().Count > 0 || d.OwnedChildren.Count > 0))
                AddCommand(menu, "公开驱动器参数…", () => _workspace.ShowParameters(d));
            AddCommand(menu, "更换操作…", () => ShowStackPicker(loc.Parent, loc.Index));
            AddCommand(menu, "在上方插入…", () => ShowStackPicker(loc.Parent, loc.Index, true), Room(loc.Parent, Layers(loc.Parent).Count + 1));
            if (Descriptor(d)?.Stacks is { Length: 1 } stacks) {
                var s = stacks[0];
                var address = new Branch(id, s.Id);
                AddCommand(menu, "聚焦子树", () => FocusBranch(address));
                if (s.CanUnwrap != null) AddCommand(menu, "解组", () => Ungroup(id, s), CanUngroup(d, s));
            }
        }
        foreach (var (parent, s) in Wrappers())
            AddCommand(menu, WrapLabel(parent, s), () => Wrap(parent, s));
        menu.Items.Add(new FAMenuFlyoutSeparator());
        bool enable = _selection.Any(key => !At(key).IsEnabled);
        AddCommand(menu, enable ? "启用" : "停用", () => Batch(enable));
        AddCommand(menu, "复制", CopySelection);
        AddCommand(menu, "粘贴到本层末尾", () => Paste(loc.Parent), CanPaste(loc.Parent));
        AddCommand(menu, "删除", () => Batch(null));
        menu.ShowAt(anchor ?? window.Layers, pointer && anchor == null);
    }

    static string WrapLabel(DriverRegistration parent, DriverStackSlot s) =>
        parent.TransparentStack == s.Id ? parent.Label : $"包裹为{parent.Label}";

    void Rename(Guid id) {
        if (_stack is not { } window || !_locations.ContainsKey(id)) return;
        var d = At(id);
        var panel = window.Inspector;
        var name = new TextBox { Text = d.Name, PlaceholderText = OperationLabel(d), MinWidth = 0 };
        AutomationProperties.SetName(name, "操作名称");
        bool finished = false;
        void Finish(bool save) {
            if (finished || window != _stack) return;
            finished = true;
            _cancelRename = null;
            _inTransientInspector = false;
            if (save && _locations.ContainsKey(id)) {
                var next = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
                var live = At(id);
                if (next != live.Name) {
                    live.Name = next;
                    return;
                }
            }
            RefreshStack();
        }
        _cancelRename = () => Finish(false);
        _inTransientInspector = true;
        name.KeyDown += (_, e) => {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            Finish(e.Key == Key.Enter);
        };
        name.LostFocus += (_, _) => Dispatcher.UIThread.Post(() => Finish(true));
        UnmountInspector();
        panel.Children.Clear();
        panel.Children.Add(Row(name, ToolIcon(FluentGlyph.CheckboxChecked, () => Finish(true), "确认名称")));
        panel.Children.Add(Label("留空恢复默认名", secondary: true));
        window.InspectorScroll.Offset = default;
        Dispatcher.UIThread.Post(() => { if (!finished && name.Focus()) name.SelectAll(); });
    }
}
