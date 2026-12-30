using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Editor;

internal sealed class InspectorSession : IDisposable {
    enum InspectorTab { Placement, Component, Layout, Modifiers, Developer }

    readonly record struct TabSpec(InspectorTab Tab, string Title, int BadgeCount = 0);

    readonly EditorWorkspace _workspace;
    readonly PluginRegistry _registry;
    readonly IInspectorHost _window;
    readonly IExperienceSettings? _experience;
    readonly IPrefabResolver? _prefabResolver;
    readonly PrefabActions? _prefabActions;
    readonly List<InspectorSection> _sections = [];
    PrefabInspectorSection? _prefabSection;
    readonly Dictionary<InspectorTab, StackPanel> _tabPages = [];
    readonly Dictionary<InspectorTab, FANavigationViewItem> _tabItems;
    readonly TextBlock _multiHint = new() {
        Text = "部分属性仅支持单独编辑。", FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, IsVisible = false
    };
    readonly TextBlock _emptyMultiHint = new() {
        Text = "所选元素没有可共同编辑的属性。", FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, IsVisible = false
    };

    IReadOnlyList<Element> _selection = [];
    ElementGeometryBar? _geometryBar;
    ArrangementPicker? _picker;
    ModifierStack? _modifiers;
    ElementCatalogEntry? _componentCatalog;
    InspectorTab _preferredTab = InspectorTab.Placement;
    InspectorTab? _activeTab;
    bool _syncingNav;

    internal InspectorSession(EditorWorkspace workspace, PluginRegistry registry, IInspectorHost window,
        IPrefabResolver? prefabResolver = null, PrefabActions? prefabActions = null) {
        _workspace = workspace;
        _registry = registry;
        _window = window;
        _prefabResolver = prefabResolver;
        _prefabActions = prefabActions;
        _tabItems = new Dictionary<InspectorTab, FANavigationViewItem> {
            [InspectorTab.Placement] = window.PlacementTab,
            [InspectorTab.Component] = window.ComponentTab,
            [InspectorTab.Layout] = window.LayoutTab,
            [InspectorTab.Modifiers] = window.ModifiersTab,
            [InspectorTab.Developer] = window.DeveloperTab
        };
        foreach (var (tab, item) in _tabItems)
            item.Tag = tab;
        if (!workspace.EditingModifierPrefab)
            _experience = workspace.Layers.FirstOrDefault()?.Surface.Services.Get<IExperienceSettings>();
        if (_experience != null)
            _experience.PropertyChanged += OnExperienceChanged;
        _window.InspectorNav.SelectionChanged += OnNavSelectionChanged;
        _workspace.SelectionChanged += OnSelectionChanged;
        _workspace.StructureChanged += RefreshSections;
        OnSelectionChanged();
    }

    internal bool HandleModifierKey(Avalonia.Input.KeyEventArgs e) => _modifiers?.HandleSelectionKey(e) == true;

    internal void FocusTarget(IDrivable target) {
        Element? owner = target switch {
            Element el => el,
            Desuwa.Framework.Modifiers.Modifier mod => mod.Owner as Element,
            OwnedModel owned => FindOwningElement(owned),
            _ => null
        };
        if (owner == null) return;
        _workspace.Select(owner, extend: false);

        var targetMod = target as Desuwa.Framework.Modifiers.Modifier
            ?? (target is OwnedModel om ? FindOwningModifier(om) : null);
        var tab = targetMod != null ? InspectorTab.Modifiers : InspectorTab.Component;
        if (_tabItems[tab].IsVisible && !_workspace.EditingModifierPrefab)
            _window.InspectorNav.SelectedItem = _tabItems[tab];

        if (targetMod != null && _modifiers != null) {
            foreach (ModifierCard card in _modifiers.Cards.Children) {
                bool match = ReferenceEquals(card.Model, targetMod);
                card.SetExpanded(match);
            }
        }
    }

    internal Control? FindFieldHost(IDrivable model, string fieldId) =>
        _window.Sections.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(c => FieldHost.TargetOf(c) is { } target &&
                ReferenceEquals(target.Model, model) &&
                string.Equals(target.FieldId, fieldId, StringComparison.Ordinal));

    internal void RefreshModifierCards() {
        if (_modifiers == null) return;
        foreach (ModifierCard card in _modifiers.Cards.Children)
            card.SyncEnabled();
    }

    static Element? FindOwningElement(OwnedModel owned) {
        ModelNode? current = owned.Owner;
        while (current != null) {
            if (current is Element el) return el;
            if (current is Desuwa.Framework.Modifiers.Modifier mod) return mod.Owner as Element;
            if (current is OwnedModel parent) current = parent.Owner;
            else break;
        }
        return null;
    }

    static Desuwa.Framework.Modifiers.Modifier? FindOwningModifier(OwnedModel owned) {
        ModelNode? current = owned.Owner;
        while (current != null) {
            if (current is Desuwa.Framework.Modifiers.Modifier mod) return mod;
            if (current is OwnedModel parent) current = parent.Owner;
            else break;
        }
        return null;
    }

    internal void Locate(ParameterSource source) {
        if (_selection.Count != 1) return;
        static bool Contains(ModelNode model, ModelNode target) =>
            model == target || model.OwnedChildren.Any(child => Contains(child, target)) ||
            DriverTree.Walk(model.Drivers).Any(driver => driver == target || driver.OwnedChildren.Any(child => Contains(child, target)));

        var modifier = _selection[0].Modifiers.FirstOrDefault(m => Contains(m, source.Model));
        var tab = modifier != null ? InspectorTab.Modifiers : InspectorTab.Component;
        if (!_tabItems[tab].IsVisible) return;
        if (!_workspace.EditingModifierPrefab) _window.InspectorNav.SelectedItem = _tabItems[tab];
        if (modifier != null) {
            foreach (ModifierCard card in _modifiers!.Cards.Children)
                if (card.Model == modifier) card.Locate(source);
        } else if (_prefabSection != null) {
            _prefabSection.Locate(source);
        } else {
            _sections.FirstOrDefault(s => s.MatchesGizmo(_selection[0]))?.Locate(source);
        }
    }

    void OnExperienceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (e.PropertyName is not (null or "" or nameof(IExperienceSettings.DevMode))) return;
        if (_preferredTab == InspectorTab.Developer && _experience?.DevMode != true)
            _preferredTab = InspectorTab.Placement;
        if (_selection.Count == 1)
            RefreshSections();
    }

    void OnSelectionChanged() {
        Clear();
        _selection = Array.AsReadOnly(_workspace.Selection.ToArray());
        _window.SetInspectorCount(_selection.Count);
        if (_selection.Count == 0)
            return;

        if (_workspace.EditingModifierPrefab) {
            _window.InspectorHeaderHost.IsVisible = false;
            RefreshSections();
            return;
        }
        if (_selection.Count == 1) {
            var header = new InspectorHeader();
            header.ShowElement(_selection[0], _registry,
                ponder => _window.OpenPonder(ponder, _registry, _workspace.ActiveLayer.Surface.Services));
            header.GotFocus += (_, _) => _workspace.Focus(null);
            _geometryBar = new ElementGeometryBar(_workspace, _selection[0], _experience);
            _window.InspectorHeaderHost.Child = new StackPanel { Spacing = 8, Children = { header, _geometryBar } };
        } else {
            var header = new StackPanel { Spacing = 2 };
            header.Children.Add(new TextBlock {
                Text = $"已选择 {_selection.Count} 个元素", FontWeight = FontWeight.SemiBold
            });
            _multiHint.IsVisible = false;
            header.Children.Add(_multiHint);
            _window.InspectorHeaderHost.Child = header;
        }

        _emptyMultiHint.IsVisible = false;
        _window.Sections.Children.Add(_emptyMultiHint);
        RefreshSections();
    }

    void RefreshSections() {
        if (_selection.Count == 0)
            return;

        var first = _selection[0];
        if (_workspace.EditingModifierPrefab) {
            if (_modifiers == null) {
                _modifiers = new ModifierStack(_workspace, _registry, _selection, _window, null);
                _window.Sections.Children.Add(_modifiers);
                _window.InspectorNav.IsPaneVisible = false;
                _window.ModifiersTab.IsVisible = true;
            }
            _modifiers.Refresh();
            return;
        }
        bool multi = _selection.Count > 1;
        bool partial = false;
        int next = 0;
        Dictionary<InspectorTab, int> rows = [];
        List<TabSpec> specs = [];

        StackPanel PageFor(InspectorTab tab) {
            if (!_tabPages.TryGetValue(tab, out var page)) {
                page = new StackPanel { Spacing = 12, IsVisible = false };
                _tabPages[tab] = page;
                _window.Sections.Children.Add(page);
            }
            return page;
        }

        void Show(InspectorTab tab, Control control) {
            var page = PageFor(tab);
            var children = page.Children;
            int row = rows.GetValueOrDefault(tab);
            if (control.Parent is Panel existing && existing != page)
                existing.Children.Remove(control);
            if (control.Parent == null)
                children.Insert(row, control);
            else if (children[row] != control)
                children.Move(children.IndexOf(control), row);
            rows[tab] = row + 1;
        }

        bool Include(InspectorTab tab, ModelRegistration entry, IReadOnlyList<object> targets, string title, Arrangement? parent = null) {
            var registration = entry.GetInspector(multi);
            if (registration == null) {
                partial |= multi && entry.GetInspector(false) != null;
                return false;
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
            Show(tab, _sections[next++].Panel);
            return true;
        }

        if (first.Parent?.Arrangement is { } parent && _registry[parent].Placement is { } placement) {
            if (placement.GetInspector(multi) != null) {
                Include(InspectorTab.Placement, placement,
                    _selection.Select(child => placement.Resolve(parent, child)).ToArray(), "位置", parent);
                specs.Add(new TabSpec(InspectorTab.Placement, multi ? "选区排版" : "位置与尺寸"));
            } else {
                partial |= multi && placement.GetInspector(false) != null;
            }
        }

        if (!multi && first is PrefabElement prefabElement) {
            _prefabSection ??= new PrefabInspectorSection(prefabElement, _workspace, _workspace.ActiveLayer.Surface, _prefabResolver, _prefabActions, _window.HostWindow);
            Show(InspectorTab.Component, _prefabSection);
            var catalog = _registry.CatalogFor(first);
            SetComponentIcon(catalog, Icon.Cube);
            specs.Add(new TabSpec(InspectorTab.Component, catalog?.Name ?? "预置"));
        } else if (_selection.All(element => element.GetType() == first.GetType())) {
            var entry = _registry[first];
            if (Include(InspectorTab.Component, entry, _selection, "组件设置")) {
                SetComponentIcon(entry.Catalog, Icon.Settings);
                var title = entry.GetInspector(multi)?.Title ?? entry.Catalog?.Name ?? "组件设置";
                specs.Add(new TabSpec(InspectorTab.Component, title));
            }
        } else {
            partial = true;
        }

        if (first is IContainer container) {
            bool hasLayoutTab = false;
            if (!multi) {
                _picker ??= new ArrangementPicker(_workspace, _registry, container);
                _picker.Refresh();
                Show(InspectorTab.Layout, _picker);
                hasLayoutTab = true;
            }
            var layout = container.Arrangement;
            if (_selection.All(element => element is IContainer c && c.Arrangement.GetType() == layout.GetType())) {
                hasLayoutTab |= Include(InspectorTab.Layout, _registry[layout],
                    _selection.Select(element => ((IContainer)element).Arrangement).ToArray(), "容器布局");
            } else {
                partial = true;
            }
            if (hasLayoutTab)
                specs.Add(new TabSpec(InspectorTab.Layout, "容器布局"));
        }

        int multiModifierCount = 0;
        if (multi) {
            // Never guess a pairing when a modifier type occurs more than once.
            foreach (var modifier in first.Modifiers) {
                var type = modifier.GetType();
                var entry = _registry[modifier];
                if (entry.GetInspector(true) != null && _selection.All(e => e.Modifiers.Count(m => m.GetType() == type) == 1)) {
                    if (Include(InspectorTab.Modifiers, entry,
                            _selection.Select(e => e.Modifiers.First(m => m.GetType() == type)).ToArray(),
                            _registry.ModifierName(modifier)))
                        multiModifierCount++;
                } else {
                    partial = true;
                }
            }
            if (!partial) {
                var firstTypes = first.Modifiers.Select(m => m.GetType()).ToHashSet();
                if (_selection.Skip(1).Any(e => e.Modifiers.Any(m => !firstTypes.Contains(m.GetType()))))
                    partial = true;
            }
        }

        while (_sections.Count > next) {
            var removed = _sections[next];
            _sections.RemoveAt(next);
            removed.Dispose();
            if (removed.Panel.Parent is Panel owner)
                owner.Children.Remove(removed.Panel);
        }

        if (!multi) {
            _modifiers ??= new ModifierStack(_workspace, _registry, _selection, _window, _prefabActions);
            Show(InspectorTab.Modifiers, _modifiers);
            _modifiers.Refresh();
            specs.Add(new TabSpec(InspectorTab.Modifiers, "修饰器", first.Modifiers.Count));
            if (_experience?.DevMode == true)
                specs.Add(new TabSpec(InspectorTab.Developer, "元素检查"));
        } else if (multiModifierCount > 0) {
            specs.Add(new TabSpec(InspectorTab.Modifiers, "修饰器", multiModifierCount));
        }

        SyncNavigation(specs, multi, partial);
    }

    void SyncNavigation(List<TabSpec> specs, bool multi, bool partial) {
        _syncingNav = true;
        try {
            HashSet<InspectorTab> available = [];
            foreach (var spec in specs) {
                available.Add(spec.Tab);
                ApplyTabSpec(_tabItems[spec.Tab], spec);
            }

            foreach (var (tab, item) in _tabItems)
                item.IsVisible = available.Contains(tab);

            bool hasPlacement = available.Contains(InspectorTab.Placement);
            _window.PlacementSeparator.IsVisible = hasPlacement && available.Count > 1;

            if (specs.Count == 0) {
                _window.InspectorNav.IsPaneVisible = false;
                _activeTab = null;
                foreach (var page in _tabPages.Values)
                    page.IsVisible = false;
                _multiHint.IsVisible = false;
                _emptyMultiHint.IsVisible = multi;
                return;
            }

            _window.InspectorNav.IsPaneVisible = true;
            _emptyMultiHint.IsVisible = false;
            _multiHint.IsVisible = multi && partial;

            InspectorTab target = _activeTab is { } current && available.Contains(current)
                ? current
                : available.Contains(_preferredTab)
                    ? _preferredTab
                    : specs[0].Tab;

            var targetItem = _tabItems[target];
            if (_window.InspectorNav.SelectedItem != targetItem)
                _window.InspectorNav.SelectedItem = targetItem;
            ActivateTab(target, userInitiated: false);
        } finally {
            _syncingNav = false;
        }
    }

    static void ApplyTabSpec(FANavigationViewItem item, TabSpec spec) {
        item.Content = spec.Title;
        ToolTip.SetTip(item, spec.Title);
        AutomationProperties.SetName(item, spec.Title);
        if (spec.BadgeCount > 0) {
            if (item.InfoBadge is { } badge)
                badge.Value = spec.BadgeCount;
            else
                item.InfoBadge = new FAInfoBadge { Value = spec.BadgeCount };
        } else {
            item.InfoBadge = null;
        }
    }

    void SetComponentIcon(ElementCatalogEntry? catalog, Icon fallback) {
        if (catalog != null && _componentCatalog == catalog) return;
        _componentCatalog = catalog;
        _window.ComponentTab.IconSource = catalog?.IconFactory?.Invoke() switch {
            FluentIcon icon => new FluentIconSource { Icon = icon.Icon, IconSize = icon.IconSize },
            FASymbolIcon symbol => new FASymbolIconSource { Symbol = symbol.Symbol },
            FAFontIcon font => new FAFontIconSource { Glyph = font.Glyph, FontFamily = font.FontFamily },
            Control custom => new CatalogIconSource(catalog.IconFactory!, custom),
            _ => new FluentIconSource { Icon = fallback }
        };
    }

    sealed class CatalogIconSource(Func<Control> factory, Control first) : FAIconSource {
        static CatalogIconSource() => FAIconHelpers.RegisterCustomIconSourceFactory(typeof(CatalogIconSource),
            source => new CatalogIcon(((CatalogIconSource)source).Create()));

        Control? _first = first;
        Control Create() {
            var icon = _first ?? factory();
            _first = null;
            return icon;
        }
    }

    sealed class CatalogIcon : FAIconElement {
        readonly Control _child;

        internal CatalogIcon(Control child) {
            _child = child;
            LogicalChildren.Add(child);
            VisualChildren.Add(child);
        }

        protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize) {
            _child.Measure(availableSize);
            return _child.DesiredSize;
        }

        protected override Avalonia.Size ArrangeOverride(Avalonia.Size finalSize) {
            _child.Arrange(new Avalonia.Rect(finalSize));
            return finalSize;
        }
    }

    void OnNavSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        if (_syncingNav)
            return;
        if (e.SelectedItem is FANavigationViewItem { Tag: InspectorTab tab }) {
            _preferredTab = tab;
            ActivateTab(tab, userInitiated: true);
        }
    }

    void ActivateTab(InspectorTab tab, bool userInitiated) {
        if (userInitiated && _activeTab != tab) {
            _workspace.Focus(null);
            _window.SectionScroll.Offset = default;
        }
        if (_activeTab != tab) {
            if (_tabPages.Remove(InspectorTab.Developer, out var previous))
                _window.Sections.Children.Remove(previous);
            if (tab == InspectorTab.Developer) {
                var page = new ElementInspection(_registry, _workspace.ActiveLayer.Surface.Document, _selection[0]);
                _tabPages.Add(tab, page);
                _window.Sections.Children.Add(page);
            }
        }
        _activeTab = tab;
        foreach (var (key, page) in _tabPages) {
            page.IsVisible = key == tab;
            if (_tabItems[key].IconSource is FluentIconSource icon)
                icon.IconVariant = key == tab ? IconVariant.Filled : IconVariant.Regular;
        }
    }

    void Clear() {
        _syncingNav = true;
        try {
            _geometryBar?.Dispose();
            _geometryBar = null;
            _picker = null;
            _prefabSection?.Dispose();
            _prefabSection = null;
            _modifiers?.Dispose();
            _modifiers = null;
            foreach (var section in _sections)
                section.Dispose();
            _sections.Clear();
            _tabPages.Clear();
            _activeTab = null;
            _componentCatalog = null;
            (_multiHint.Parent as Panel)?.Children.Remove(_multiHint);
            _window.InspectorHeaderHost.Child = null;
            _window.Sections.Children.Clear();
            _selection = [];
        } finally {
            _syncingNav = false;
        }
    }

    public void Dispose() {
        if (_experience != null)
            _experience.PropertyChanged -= OnExperienceChanged;
        _window.InspectorNav.SelectionChanged -= OnNavSelectionChanged;
        _workspace.SelectionChanged -= OnSelectionChanged;
        _workspace.StructureChanged -= RefreshSections;
        Clear();
    }
}
