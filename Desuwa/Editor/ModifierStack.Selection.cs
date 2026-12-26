using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Prefabs;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

public partial class ModifierStack {
    readonly HashSet<Modifier> _selected = [];
    Modifier? _anchor;
    internal bool CanLink => Scoped != null && !Workspace.EditingModifierPrefab;
    Modifier[] SelectedMembers() => Element.Modifiers.Where(_selected.Contains).ToArray();

    void InitializeSelection() {
        SelectMode.IsCheckedChanged += (_, _) => RefreshSelection();
        SelectAll.Click += (_, _) => {
            if (_selected.Count == Element.Modifiers.Count) _selected.Clear();
            else _selected.UnionWith(Element.Modifiers);
            RefreshSelection();
        };
        CreatePrefab.Click += (_, _) => _ = SavePrefabAsync(SelectedMembers());
        var menu = new FAMenuFlyout();
        BatchMore.Flyout = menu;
        menu.Opening += (_, _) => {
            menu.Items.Clear();
            var items = SelectedMembers();
            if (items.Length == 0) return;
            void Add(string text, Action action, bool enabled = true) {
                var item = new FAMenuFlyoutItem { Text = text, IsEnabled = enabled };
                item.Click += (_, _) => {
                    menu.Hide();
                    if (!_disposed && items.All(m => m.Owner == Element)) action();
                };
                menu.Items.Add(item);
            }
            bool enable = items.Any(m => !m.IsEnabled);
            Add(enable ? "启用所选" : "停用所选", () => Workspace.EditStructure(() => {
                foreach (var m in items) m.IsEnabled = enable;
            }), !enable || items.All(m => m.IsEnabled || Issue(m) == null));
            var stack = Element.Modifiers;
            var issue = items.Select(m => Issue(m, adding: true)).FirstOrDefault(s => s != null);
            Add(issue == null ? "复制所选" : $"无法复制：{issue}", () => {
                var copies = items.Select(Registry.Duplicate).ToArray();
                int index = stack.IndexOf(items[^1]) + 1;
                _selected.Clear();
                _selected.UnionWith(copies);
                _anchor = copies[0];
                Workspace.EditStructure(() => {
                    foreach (var copy in copies) stack.Insert(index++, copy);
                });
                Reveal(index - copies.Length);
            }, issue == null);
            Add("上移", () => ShiftSelection(items, -1), items[0] != stack[0]);
            Add("下移", () => ShiftSelection(items, 1), items[^1] != stack[^1]);
            menu.Items.Add(new FAMenuFlyoutSeparator());
            Add("删除所选", () => {
                SelectMode.IsChecked = false;
                Workspace.EditStructure(() => {
                    foreach (var m in items) stack.Remove(m);
                });
            });
        };
    }

    internal bool HandleSelectionKey(KeyEventArgs e) {
        if (SelectMode.IsChecked != true || !IsEffectivelyVisible) return false;
        if (e.Key == Key.Escape) SelectMode.IsChecked = false;
        else if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control && IsKeyboardFocusWithin) {
            _selected.UnionWith(Element.Modifiers);
            RefreshSelection();
        } else return false;
        return true;
    }

    internal void SelectMember(Modifier member, bool shift) {
        SelectMode.IsChecked = true;
        var stack = Element.Modifiers;
        if (shift && _anchor?.Owner == Element) {
            int a = stack.IndexOf(_anchor), b = stack.IndexOf(member);
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _selected.Add(stack[i]);
        } else {
            if (!_selected.Add(member)) _selected.Remove(member);
            _anchor = member;
        }
        RefreshSelection();
    }

    void RefreshSelection() {
        var stack = Element.Modifiers;
        SelectMode.IsVisible = stack.Count > 0;
        if (stack.Count == 0) SelectMode.IsChecked = false;
        if (_anchor?.Owner != Element) _anchor = null;
        bool active = SelectMode.IsChecked == true;
        if (!active) {
            _selected.Clear();
            _anchor = null;
        } else _selected.RemoveWhere(m => m.Owner != Element);
        foreach (ModifierCard card in Cards.Children) card.SetSelection(active, _selected.Contains(card.Model));
        AddButton.IsVisible = !active;
        BatchBar.IsVisible = active;
        SelectMode.Content = active ? "完成" : "多选";
        BatchHint.IsVisible = false;
        if (!active) return;
        var items = SelectedMembers();
        SelectAll.Content = $"已选 {items.Length}";
        SelectAll.IsChecked = items.Length == stack.Count ? true : items.Length == 0 ? false : null;
        BatchMore.IsEnabled = items.Length != 0;
        CreatePrefab.IsVisible = CanLink;
        var hint = items.Length == 0 ? "勾选修饰器，或按住 Shift 点击标题连续选择。" : !CanLink ? null :
            items.Any(m => m is PrefabModifier) ? "已有预置需先解包才能合并。" :
            stack.IndexOf(items[^1]) - stack.IndexOf(items[0]) + 1 != items.Length ? "保存为预置需要连续选择。" : null;
        CreatePrefab.IsEnabled = hint == null;
        SelectionHint.Text = hint;
        BatchHint.IsVisible = hint != null;
    }

    void ShiftSelection(Modifier[] items, int delta) {
        var stack = Element.Modifiers;
        if (delta > 0) Array.Reverse(items);
        Workspace.EditStructure(() => {
            foreach (var member in items) {
                int index = stack.IndexOf(member);
                stack.Move(index, index + delta);
            }
        });
        Reveal(stack.IndexOf(items[0]));
    }

    internal void MoveSelectionTo(int boundary) {
        var stack = Element.Modifiers;
        var selected = SelectedMembers();
        int at = boundary - stack.Take(boundary).Count(_selected.Contains);
        var order = stack.Where(m => !_selected.Contains(m)).ToList();
        order.InsertRange(at, selected);
        if (stack.SequenceEqual(order)) return;
        Workspace.EditStructure(() => {
            for (int i = 0; i < order.Count; i++)
                if (stack[i] != order[i]) stack.Move(stack.IndexOf(order[i]), i);
        });
        Reveal(at);
    }
}
