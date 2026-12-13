using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Editor;

internal sealed class InspectorSession : IDisposable {
    readonly EditorWorkspace _workspace;
    readonly PluginRegistry _registry;
    readonly EditorToolWindow _window;
    readonly List<InspectorSection> _sections = [];
    readonly TextBlock _hint = new() { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
    IReadOnlyList<Element> _selection = [];
    ArrangementPicker? _picker;
    ModifierStack? _modifiers;

    internal InspectorSession(EditorWorkspace workspace, PluginRegistry registry, EditorToolWindow window) {
        _workspace = workspace;
        _registry = registry;
        _window = window;
        _workspace.SelectionChanged += OnSelectionChanged;
        _workspace.StructureChanged += RefreshSections;
        OnSelectionChanged();
    }

    void OnSelectionChanged() {
        Clear();
        _selection = Array.AsReadOnly(_workspace.Selection.ToArray());
        _window.SetInspectorCount(_selection.Count);
        if (_selection.Count == 0)
            return;
        if (_selection.Count == 1) {
            var header = new InspectorHeader();
            header.ShowElement(_selection[0], _registry);
            header.GotFocus += (_, _) => _workspace.Focus(null);
            _window.Sections.Children.Add(header);
        } else {
            _window.Sections.Children.Add(new TextBlock {
                Text = $"已选择 {_selection.Count} 个元素", FontWeight = FontWeight.SemiBold
            });
        }
        RefreshSections();
    }

    void RefreshSections() {
        if (_selection.Count == 0)
            return;
        var children = _window.Sections.Children;
        var first = _selection[0];
        bool multi = _selection.Count > 1;
        bool partial = false;
        int next = 0;
        int row = 1; // The selection header is always first.

        void Show(Control control) {
            if (control.Parent == null)
                children.Insert(row, control);
            else if (children[row] != control)
                children.Move(children.IndexOf(control), row);
            row++;
        }

        void Include(PluginRegistration entry, IReadOnlyList<object> targets, string title, Arrangement? parent = null) {
            var registration = entry.GetInspector(multi, parent != null);
            if (registration == null) {
                partial |= multi && entry.GetInspector(false, parent != null) != null;
                return;
            }
            // Match actual instances, not types: two modifiers of one kind can trade places.
            int index = next;
            while (index < _sections.Count && !_sections[index].Matches(registration, targets, parent))
                index++;
            if (index == _sections.Count) {
                var section = new InspectorSection(_workspace, _selection, registration, targets, parent, title);
                _sections.Insert(next, section);
            } else if (index != next) {
                var section = _sections[index];
                _sections.RemoveAt(index);
                _sections.Insert(next, section);
            }
            Show(_sections[next++].Panel);
        }

        if (first.Parent?.Arrangement is { } parent) {
            var layout = _registry[parent.GetType()];
            if (layout.GetInspector(multi, placement: true) != null)
                Include(layout, _selection.Select(child => layout.ResolvePlacement(parent, child)).ToArray(), "位置", parent);
            else
                partial |= multi && layout.GetInspector(false, placement: true) != null;
        }
        if (_selection.All(element => element.GetType() == first.GetType()))
            Include(_registry[first.GetType()], _selection, "组件设置");
        else
            partial = true;

        if (first is IContainer container) {
            if (!multi) {
                _picker ??= new ArrangementPicker(_workspace, _registry, container);
                _picker.Refresh();
                Show(_picker);
            }
            var layout = container.Arrangement;
            if (_selection.All(element => element is IContainer c && c.Arrangement.GetType() == layout.GetType()))
                Include(_registry[layout.GetType()], _selection.Select(element => ((IContainer)element).Arrangement).ToArray(), "容器布局");
            else
                partial = true;
        }
        if (multi) {
            // Never guess a pairing when a modifier type occurs more than once.
            foreach (var modifier in first.Modifiers) {
                var type = modifier.GetType();
                var entry = _registry[type];
                if (entry.GetInspector(true) != null && _selection.All(e => e.Modifiers.Count(m => m.GetType() == type) == 1))
                    Include(entry, _selection.Select(e => e.Modifiers.First(m => m.GetType() == type)).ToArray(),
                        _registry.ModifierName(modifier));
                else
                    partial = true;
            }
        }
        while (_sections.Count > next) {
            var removed = _sections[next];
            _sections.RemoveAt(next);
            removed.Dispose();
            children.Remove(removed.Panel);
        }
        if (!multi) {
            if (_modifiers == null) {
                _modifiers = new ModifierStack(_workspace, _registry, _selection, _window.SectionScroll);
                children.Add(_modifiers);
            }
            _modifiers.Refresh();
        } else if (partial || next == 0) {
            _hint.Text = next == 0 ? "所选元素没有可共同编辑的属性。" : "部分属性仅支持单独编辑。";
            Show(_hint);
        } else {
            children.Remove(_hint);
        }
    }

    void Clear() {
        _picker = null;
        _modifiers?.Dispose();
        _modifiers = null;
        foreach (var section in _sections)
            section.Dispose();
        _sections.Clear();
        _window.Sections.Children.Clear();
        _selection = [];
    }

    public void Dispose() {
        _workspace.SelectionChanged -= OnSelectionChanged;
        _workspace.StructureChanged -= RefreshSections;
        Clear();
    }
}
