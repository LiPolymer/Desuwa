using System;
using System.Collections.Immutable;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using FluentAvalonia.UI.Controls;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    static void AddCommand(FAMenuFlyout menu, string label, Action action, bool enabled = true) {
        var item = new FAMenuFlyoutItem { Text = label, IsEnabled = enabled };
        item.Click += (_, _) => { menu.Hide(); action(); };
        menu.Items.Add(item);
    }

    void PropertyMenu(bool pointer, DriverSlot? selected = null) {
        var menu = new FAMenuFlyout();
        if (selected == null && _slots.Count > 1) {
            foreach (var choice in _slots)
                AddCommand(menu, choice.Label, () => PropertyMenu(false, choice));
        } else {
            var slot = selected ?? _slots[0];
            var bound = HasLayers(slot);
            AddCommand(menu, "添加驱动器…", () => { ShowPicker(slot); _flyout.ShowAt(this); });
            AddCommand(menu, "打开驱动器堆栈", () => OpenStack(slot));
            menu.Items.Add(new FAMenuFlyoutSeparator());
            AddCommand(menu, "复制堆栈", () => _clipboard = _model.Drivers.FindAll(d => d.Target == slot.Id), bound);
            AddCommand(menu, "粘贴到末尾", () => {
                if (CanPaste(default))
                    _model.Drivers = _model.Drivers.AddRange(_clipboard.ConvertAll(d => DriverTree.Copy(d, slot.Id)));
            }, CanPaste(default));
            if (_model is not SceneVariable && slot.ReadBase != null)
                AddCommand(menu, bound ? "提取为变量…" : "新建变量并绑定…", () => {
                    OpenStack(slot);
                    if (_stack != null) BeginExtract(_stack.Footer, slot);
                }, CanExtract(slot));
            var paused = _stackSlot == slot && _stack?.Pause.IsChecked == true;
            AddCommand(menu, paused ? "恢复驱动预览" : "旁路预览", () => {
                OpenStack(slot);
                if (_stack != null) _stack.Pause.IsChecked = !paused;
            }, bound);
            menu.Items.Add(new FAMenuFlyoutSeparator());
            AddCommand(menu, "清空驱动器", () => _model.Drivers = _model.Drivers.RemoveAll(d => d.Target == slot.Id), bound);
        }
        menu.ShowAt(this, pointer);
    }

    void TreeMenu(Guid id, bool pointer) {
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
        bool enable = _selection.Any(key => !At(key).Enabled);
        AddCommand(menu, enable ? "启用" : "停用", () => Batch(enable));
        AddCommand(menu, "复制", CopySelection);
        AddCommand(menu, "粘贴到本层末尾", () => Paste(loc.Parent), CanPaste(loc.Parent));
        AddCommand(menu, "删除", () => Batch(null));
        menu.ShowAt(window.Layers, pointer);
    }

    static string WrapLabel(DriverSourceDescriptor parent, DriverStackSlot s) =>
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
            if (save && _locations.TryGetValue(id, out var pos)) {
                var next = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
                var live = At(id);
                if (next != live.Name) {
                    SetLayers(Layers(pos.Parent).SetItem(pos.Index, live with { Name = next }), pos.Parent);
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
        panel.Children.Clear();
        panel.Children.Add(Row(name, ToolIcon(FluentGlyph.CheckboxChecked, () => Finish(true), "确认名称")));
        panel.Children.Add(Label("留空恢复默认名", secondary: true));
        window.InspectorScroll.Offset = default;
        Dispatcher.UIThread.Post(() => { if (!finished && name.Focus()) name.SelectAll(); });
    }
}
