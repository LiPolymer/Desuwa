using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed record ParameterRow(string Group, ParameterDefinition? Definition, ParameterSource? Source,
    string Summary, bool Expanded = false, string? StatusBadge = null, bool HasConflict = false, string? StatusTip = null) {
    public bool CanMove => Definition != null;
    public bool IsGroup => Definition == null && Source == null;
    public bool IsCandidate => Definition == null && Source != null;
    public bool HasSource => Source != null;
    public bool IsMissing => Definition != null && Source == null;
    public bool ShowSourceIcon => !IsGroup;
    public bool ShowSubtitle => !IsGroup && ShortPath.Length > 0;
    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadge);
    public bool IsPublished => IsCandidate && HasStatusBadge && !HasConflict;
    public double TitleOpacity => IsPublished ? 0.62 : 1.0;
    public FontWeight Weight => IsGroup ? FontWeight.SemiBold : FontWeight.Normal;
    public string Title => Definition?.Name ?? Source?.Label ?? GroupTitle(Group);
    public string Path => Source?.Path ?? (IsGroup ? "双击名称重命名，拖动已有参数到此分组" : $"找不到来源 · {Definition!.Target}");
    public string ShortPath => IsCandidate
        ? Source!.Path
        : IsMissing
            ? $"找不到来源 · {Definition!.Target}"
            : Source?.Path ?? "";
    public FluentGlyph SourceIcon => Source switch {
        null when IsMissing => FluentGlyph.Warning,
        { IsOwned: true } => FluentGlyph.Cube,
        { Model: SceneVariable } => FluentGlyph.Braces,
        { Model: Driver } => FluentGlyph.Flash,
        _ => FluentGlyph.Tag
    };
    public FluentGlyph EditActionIcon => IsMissing ? FluentGlyph.ArrowSwap : FluentGlyph.Edit;
    public string EditActionTip => IsMissing ? "修复来源…" : "编辑默认值";
    public string ValueTip => CanMove ? Source == null ? "点击或双击修复来源" : $"{Summary} · 双击编辑默认值" : Path;
    public static string GroupTitle(string group) => group.Length == 0 ? "未分组" : group;
}

public partial class ParametersWindow : Window {
    enum Page { Manage, Pick, Preview, Edit }
    Page _page;
    EditorWorkspace _workspace = null!;
    SceneSurface Surface => _workspace.ActiveLayer.Surface;
    SceneDocument Document => Surface.Document;
    SceneObserver? _observer;
    ParameterPicker _picker = null!;
    ParameterPreview? _preview;
    double _previewHeight = 160;
    readonly Dictionary<Guid, ParameterValue> _previewValues = [];
    Action<ParameterSource> _locate = null!;
    string _title = "";
    bool _pending, _refreshing;
    Guid? _selected, _replace;
    string? _selectedGroup;
    IDrivable? _context;
    ExposedParameter? _editing;
    ParameterValue _draft;
    Action<bool>? _finishRename;
    readonly HashSet<string> _collapsed = [];
    // Groups are stored on parameters. Empty drop targets exist only until populated or closed.
    readonly List<string> _emptyGroups = [];
    ImmutableList<ParameterDefinition> _definitions = [];
    Dictionary<Guid, ExposedParameter> _resolved = [];
    IReadOnlyList<ParameterSource> _candidates = [];
    ParameterRow? Current => Rows.SelectedItem as ParameterRow;

    public ParametersWindow() => InitializeComponent();

    internal void ShowFor(EditorWorkspace workspace, Window owner, Action<ParameterSource> locate) {
        _workspace = workspace;
        _locate = locate;
        _title = workspace.EditingModifierPrefab ? "修饰器预置参数" : workspace.EditingPrefab ? "预置参数" : "壁纸参数";
        Title = $"Desuwa · {_title}";
        if (workspace.EditingModifierPrefab) SelectionScope.Content = "修饰器";
        _picker = new ParameterPicker(workspace, this, Publish);
        _picker.PickingChanged += PickingChanged;
        PickField.Click += (_, _) => _picker.IsPicking = PickField.IsChecked == true;
        Dismiss.Click += (_, _) => Close();
        Back.Click += (_, _) => Manage();
        Preview.Click += (_, _) => Open(Page.Preview);
        AddSource.Click += (_, _) => Pick();
        AddGroup.Click += (_, _) => NewGroup();
        Apply.Click += (_, _) => Accept();
        Scope.SelectionChanged += (_, _) => Filter();
        Search.TextChanging += (_, _) => {
            ClearSearch.IsVisible = !string.IsNullOrEmpty(Search.Text);
            Filter();
        };
        ClearSearch.Click += (_, _) => {
            Search.Clear();
            Search.Focus();
        };
        Rows.SelectionChanged += (_, _) => { if (!_refreshing) SelectRow(); };
        Rows.ContextRequested += OnContext;
        KeyDown += OnPanelKey;
        _observer = new SceneObserver(Document, ScheduleRefresh);
        workspace.SelectionChanged += SelectionChanged;
        Closed += (_, _) => {
            workspace.SelectionChanged -= SelectionChanged;
            _picker.PickingChanged -= PickingChanged;
            _picker.Dispose();
            PickingStateChanged?.Invoke(false);
            _observer.Dispose();
            _observer = null;
            ClearEditors();
        };
        Manage();
        this.ShowBeside(owner);
    }

    internal event Action<bool>? PickingStateChanged;
    internal void StopPicking() => _picker.IsPicking = false;

    void PickingChanged() {
        PickField.IsChecked = _picker.IsPicking;
        PickingStateChanged?.Invoke(_picker.IsPicking);
        SelectRow();
    }

    void OnPanelKey(object? sender, KeyEventArgs e) {
        if (e.Handled || _finishRename != null) return;
        if (e.Key == Key.Escape) {
            if (_pointer != null) _pointer.Capture(null);
            else if (_picker.IsPicking) _picker.IsPicking = false;
            else if (_page != Page.Manage) Manage();
            else if (!string.IsNullOrEmpty(Search.Text)) Search.Clear();
            else Close();
        } else if (e.Key == Key.Enter && _page == Page.Pick && (Rows.IsKeyboardFocusWithin || Search.IsFocused)) {
            Accept();
        } else if (_page == Page.Manage && Rows.IsKeyboardFocusWithin && Current is { } row) {
            switch (e.Key) {
                case Key.Delete: Remove(row); break;
                case Key.F2: Rename(row); break;
                case Key.Enter: OpenValue(row); break;
                case Key.Left when row is { IsGroup: true, Expanded: true }:
                case Key.Right when row is { IsGroup: true, Expanded: false }: Toggle(row); break;
                default: return;
            }
        } else return;
        e.Handled = true;
    }

    void SelectionChanged() {
        if (_page == Page.Pick && Scope.SelectedIndex == 0) Filter();
    }

    void ScheduleRefresh() {
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(() => {
            if (_pending && _observer != null) Refresh();
        }, DispatcherPriority.Background);
    }

    // Append implicit variables only when an edit needs an explicit order. Keep broken entries in place.
    static ImmutableList<ParameterDefinition> Ordered(SceneDocument document, IReadOnlyList<ExposedParameter> resolved) {
        var result = document.Parameters;
        foreach (var parameter in resolved)
            if (parameter.Source.Model is SceneVariable && !result.Exists(d => d.Id == parameter.Id))
                result = result.Add(parameter.Definition);
        return result;
    }

    internal static void ToggleVariable(EditorWorkspace workspace, SceneVariable variable) {
        var surface = workspace.ActiveLayer.Surface;
        var document = surface.Document;
        workspace.Checkpoint();
        variable.IsExposed = !variable.IsExposed;
        document.Parameters = variable.IsExposed
            ? Ordered(document, ParameterCatalog.Resolve(document, surface.Registry))
            : document.Parameters.RemoveAll(p => p.Id == variable.Id);
        workspace.Checkpoint();
    }

    internal void ShowSource(IDrivable model, string? field) {
        Activate();
        if (field != null && _workspace.ParameterCandidates().FirstOrDefault(s =>
                s.Model == model && (model is SceneVariable || s.Field?.Id == field)) is { } source)
            Publish(source);
        else Pick(model: model);
    }

    internal void Publish(ParameterSource source) => Publish(source, null);

    void Pick(Guid? replace = null, IDrivable? model = null) {
        _refreshing = true;
        _replace = replace;
        _context = model;
        ContextScope.IsVisible = model != null;
        Scope.SelectedIndex = model != null ? 3 : _workspace.EditingModifierPrefab ? 2 : _workspace.SelectionCount > 0 ? 0 : 2;
        Open(Page.Pick);
        Search.Focus();
    }

    void Manage(Guid? select = null) {
        if (select != null) {
            _selected = select;
            _selectedGroup = null;
        }
        _replace = null;
        _context = null;
        _candidates = [];
        _editing = null;
        Open(Page.Manage);
        if (select != null && Rows.SelectedIndex >= 0) Rows.ScrollIntoView(Rows.SelectedIndex);
    }

    void Open(Page page) {
        if (_page == Page.Preview && PreviewHost.IsVisible && EditorPane.RowDefinitions[0].Height.IsAbsolute)
            _previewHeight = Math.Clamp(EditorPane.RowDefinitions[0].Height.Value, 104, 300);
        if (page != Page.Preview)
            _previewValues.Clear();
        if (page != Page.Manage) _picker.IsPicking = false;
        _refreshing = true;
        _page = page;
        Search.Clear();
        EditorScroll.Offset = default;
        Refresh();
    }

    void ClearEditors() {
        var preview = _preview;
        _preview = null;
        PreviewHost.Child = null;
        preview?.Dispose();
        Editors.Children.Clear();
    }

    void Refresh() {
        _pending = false;
        _observer!.Arm();
        var resolved = ParameterCatalog.Resolve(Document, Surface.Registry);
        _resolved = resolved.ToDictionary(p => p.Id);
        _definitions = Ordered(Document, resolved);
        _emptyGroups.RemoveAll(group => _definitions.Exists(d => d.Group == group));
        if (_replace != null && !_definitions.Exists(p => p.Id == _replace)) { Manage(); return; }
        if (_editing is { } old) {
            if (!_resolved.TryGetValue(old.Id, out var current) || current.Source.Model != old.Source.Model ||
                current.Definition != old.Definition || current.DefaultValue != old.DefaultValue) { Manage(); return; }
            if (Editors.Children.Count > 0 && _preview == null) return;
        }
        _refreshing = false;
        Heading.Text = _page switch {
            Page.Pick => _replace == null ? "公开属性" : "更换来源", Page.Preview => "参数预览",
            Page.Edit => "编辑默认值", _ => _title
        };
        Preview.IsVisible = AddSource.IsVisible = PickField.IsVisible = AddGroup.IsVisible = _page == Page.Manage;
        Preview.IsEnabled = _resolved.Count != 0;
        Back.IsVisible = _page != Page.Manage;
        Scope.IsVisible = _page == Page.Pick;
        Rows.IsVisible = Filters.IsVisible = _page is Page.Manage or Page.Pick;
        EditorPane.IsVisible = !Rows.IsVisible;
        bool isPreview = _page == Page.Preview;
        if (isPreview && PreviewHost.IsVisible && EditorPane.RowDefinitions[0].Height.IsAbsolute)
            _previewHeight = Math.Clamp(EditorPane.RowDefinitions[0].Height.Value, 104, 300);
        PreviewHost.IsVisible = PreviewSplitter.IsVisible = isPreview;
        EditorPane.RowDefinitions[0].MinHeight = isPreview ? 104 : 0;
        EditorPane.RowDefinitions[0].MaxHeight = isPreview ? 300 : 0;
        EditorPane.RowDefinitions[0].Height = isPreview ? new GridLength(_previewHeight) : new GridLength(0);
        EditorPane.RowDefinitions[1].Height = isPreview ? new GridLength(6) : new GridLength(0);
        EmptyHint.IsVisible = false;
        Apply.IsVisible = _page is Page.Pick or Page.Edit;
        ClearEditors();
        if (_page == Page.Preview) {
            Status("在独立场景中试用，不修改来源或覆盖值");
            RenderPreview();
        } else if (_editing is { } parameter) {
            Status("保存将修改来源的默认值，可撤销");
            Apply.Content = "保存默认值";
            Apply.IsEnabled = false;
            _draft = parameter.DefaultValue;
            var (editor, _) = parameter.CreateEditor(_draft, value => {
                _draft = value;
                Apply.IsEnabled = value != parameter.DefaultValue;
            }, Surface.Root.Services);
            AutomationProperties.SetName(editor, parameter.Name);
            var divider = new Border { Height = 1, Margin = new Thickness(0, 2, 0, 4) };
            divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("DividerStrokeColorDefaultBrush"));
            Editors.Children.Add(BuildEditHeader(parameter));
            Editors.Children.Add(divider);
            Editors.Children.Add(editor);
        } else {
            if (_page == Page.Pick) _candidates = _workspace.ParameterCandidates();
            Filter();
        }
    }

    Control BuildEditHeader(ExposedParameter parameter) {
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        var name = new TextBlock {
            Text = parameter.Name,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(name);
        if (parameter.HasDrivers) {
            var fx = CreateFxBadge("此参数受驱动器控制，修改的是其基础值");
            Grid.SetColumn(fx, 1);
            titleRow.Children.Add(fx);
        }
        var locate = new Button {
            Content = new FluentIcon { Icon = FluentGlyph.Location, FontSize = 14 },
            Width = 28,
            Height = 28
        };
        locate.Classes.Add("tool");
        ToolTip.SetTip(locate, "定位来源");
        AutomationProperties.SetName(locate, "定位来源");
        locate.Click += (_, _) => _locate(parameter.Source);
        Grid.SetColumn(locate, 2);
        titleRow.Children.Add(locate);

        var unit = parameter.Descriptor.Unit;
        var pathText = string.IsNullOrEmpty(unit) ? parameter.Source.Path : $"{parameter.Source.Path} · 单位 {unit}";
        var path = new TextBlock {
            Text = pathText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        path.Bind(TextBlock.ForegroundProperty, path.GetResourceObservable("TextFillColorSecondaryBrush"));

        var stack = new StackPanel { Spacing = 4, Children = { titleRow, path } };
        if (parameter.HasDrivers) {
            var note = new TextBlock {
                Text = "受驱动器控制，当前修改的是基础值",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            };
            note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("TextFillColorTertiaryBrush"));
            stack.Children.Add(note);
        }
        return stack;
    }

    static Border CreateFxBadge(string tip) {
        var badge = new Border {
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "fx", FontSize = 10.5, FontWeight = FontWeight.SemiBold, FontStyle = FontStyle.Italic }
        };
        badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("SubtleFillColorSecondaryBrush"));
        ToolTip.SetTip(badge, tip);
        return badge;
    }

    static bool Within(ModelNode model, IDrivable? owner) {
        while (model != owner) {
            if (model is not OwnedModel { Owner: { } parent }) return false;
            model = parent;
        }
        return true;
    }

    static string Summary(ExposedParameter? parameter) {
        if (parameter == null) return "需要修复";
        var value = parameter.DefaultValue;
        var units = parameter.Descriptor;
        var field = parameter.Source.Field;
        string text;
        if (value.TryGetSignal(out var sig)) {
            text = sig.Kind switch {
                DriverValueKind.Number => $"{sig.AsNumber() * units.DisplayScale:0.###}{units.Unit}",
                DriverValueKind.Vector2 => sig.FormatVector(units.DisplayScale) + units.Unit,
                DriverValueKind.Bool => sig.AsBool() ? "开" : "关",
                DriverValueKind.Color => DriverValue.FormatColor(sig.AsColor()),
                _ when field is { Choices.Length: > 0 } => field.Choices.FirstOrDefault(c => c.Id == sig.AsString())?.Label ?? sig.AsString(),
                _ => sig.AsString() is { Length: > 0 } s ? s : "空文本"
            };
        } else if (field is { Choices.Length: > 0 }) {
            var encoded = value.ReadJson()?.GetValue<string>();
            text = field.Choices.FirstOrDefault(c => c.Id == encoded)?.Label ?? encoded ?? "复合属性";
        } else {
            text = "复合属性";
        }
        return parameter.HasDrivers ? $"fx · {text}" : text;
    }

    void Filter() {
        if (_refreshing || _page is not (Page.Manage or Page.Pick)) return;
        _refreshing = true;
        _finishRename?.Invoke(false);
        var query = Search.Text?.Trim() ?? "";
        bool Matches(string text) => text.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        var rows = new List<ParameterRow>();
        int index;
        if (_page == Page.Pick) {
            foreach (var s in _candidates) {
                bool included = Scope.SelectedIndex switch {
                    0 => _workspace.EditingModifierPrefab ? s.Variable == null : s.Element != null && _workspace.Selection.Contains(s.Element),
                    1 => s.Variable != null,
                    3 => Within(s.Model, _context),
                    _ => true
                };
                if (!included || (!Matches(s.Path) && !Matches(s.Label))) continue;
                var conflict = Conflict(s, _replace);
                bool existing = conflict != null && conflict.Target == s.Target;
                string? badge = existing ? "已公开" : conflict != null ? "重叠" : null;
                string? tip = existing ? "该属性已公开，点击后可定位" : conflict != null ? $"与「{conflict.Name}」重叠" : null;
                rows.Add(new("", null, s, s switch {
                    { IsOwned: true } => "整个对象", { Model: SceneVariable } => "变量", { Model: Driver } => "驱动器", _ => "属性"
                }, StatusBadge: badge, HasConflict: conflict != null && !existing, StatusTip: tip));
            }
            index = rows.FindIndex(r => r.Source!.Target == Current?.Source?.Target);
        } else {
            foreach (var group in _definitions.GroupBy(p => p.Group)) {
                bool all = Matches(ParameterRow.GroupTitle(group.Key));
                bool expanded = !_collapsed.Contains(group.Key) || query.Length != 0;
                int start = rows.Count, count = 0;
                foreach (var d in group) {
                    var parameter = _resolved.GetValueOrDefault(d.Id);
                    if (!all && !Matches(d.Name) && !Matches(parameter?.Source.Path ?? d.Target)) continue;
                    count++;
                    if (expanded) rows.Add(new(d.Group, d, parameter?.Source, Summary(parameter)));
                }
                if (count > 0) rows.Insert(start, new(group.Key, null, null, count.ToString(), expanded));
            }
            foreach (var group in _emptyGroups)
                if (Matches(group)) rows.Add(new(group, null, null, "0", !_collapsed.Contains(group)));
            index = rows.FindIndex(r => r.IsGroup ? r.Group == _selectedGroup : r.Definition?.Id == _selected);
        }
        Rows.ItemsSource = rows;
        Rows.SelectedIndex = rows.Count == 0 ? -1 : Math.Max(0, index);
        _refreshing = false;
        EmptyHint.IsVisible = rows.Count == 0;
        EmptyHint.Text = _page == Page.Pick ? "没有可用来源，请更改范围或搜索词。" : query.Length > 0
            ? "没有匹配的参数" : "点击「拾取」选择属性，或点「添加」从列表中选择";
        SelectRow();
    }

    void Status(string text) {
        Hint.Text = text;
        ToolTip.SetTip(Hint, text);
    }

    void SelectRow() {
        if (_page == Page.Manage) {
            _selected = Current?.Definition?.Id;
            _selectedGroup = Current is { IsGroup: true } row ? row.Group : null;
            Status(_picker.IsPicking ? "点击属性公开 · Shift 连续拾取 · Esc 退出" :
                _selectedGroup != null && _emptyGroups.Contains(_selectedGroup) ? "将已有参数移入此分组，空分组不会保存" :
                "双击名称或 F2 重命名 · 悬停显示快捷操作 · 右键更多");
        } else if (_page == Page.Pick) {
            var conflict = Current?.Source is { } source ? Conflict(source, _replace) : null;
            bool existing = conflict != null && _replace == null && conflict.Target == Current?.Source?.Target;
            Apply.Content = existing ? "查看参数" : _replace == null ? "公开" : "更换";
            Apply.IsEnabled = Current != null && (existing || conflict == null);
            Status(existing ? "该属性已公开" : conflict != null ? $"与「{conflict.Name}」重叠，请先取消公开该参数" :
                _replace != null ? "更换到其他变量或更改类型可能使原覆盖失效" : "双击或按 Enter 直接公开，默认值沿用来源");
        }
    }

    ParameterDefinition? Conflict(ParameterSource source, Guid? except) =>
        _definitions.Find(p => p.Id != except && p.Target == source.Target) ??
        _resolved.Values.FirstOrDefault(p => p.Id != except && p.Source.ConflictsWith(source))?.Definition;

    void Accept() {
        if (!Apply.IsEnabled || _pending) return;
        if (_page == Page.Pick && Current?.Source is { } source) Publish(source, _replace);
        else if (_editing is { } parameter) {
            _workspace.Checkpoint();
            parameter.SetDefault(_draft);
            _workspace.Checkpoint();
            Manage(parameter.Id);
        }
    }

    void Publish(ParameterSource source, Guid? replace) {
        if (_pending) Refresh();
        if (Conflict(source, replace) is { } conflict) {
            Reveal(conflict);
            if (conflict.Target != source.Target) Status($"与「{conflict.Name}」重叠，请先取消公开该参数");
            return;
        }
        var old = _definitions.Find(p => p.Id == replace);
        var variable = source.Model as SceneVariable;
        var id = variable?.Id ?? (old != null && old.Target != $"variable:{old.Id:D}" ? old.Id : Guid.NewGuid());
        string name = old?.Name ?? source.Label, group = old?.Group ?? "";
        int split = name.LastIndexOf('/');
        if (old == null && variable != null && split > 0 && split < name.Length - 1 && name[(split + 1)..].Trim().Length > 0) {
            group = name[..split].Trim();
            name = name[(split + 1)..].Trim();
        }
        var definition = new ParameterDefinition(id, name, group, source.Target);
        var next = old != null ? _definitions.Replace(old, definition) : _definitions.Add(definition);
        Commit(next, definition, old, variable);
    }

    void Reveal(ParameterDefinition definition) {
        _collapsed.Remove(definition.Group);
        Manage(definition.Id);
    }

    void Commit(ImmutableList<ParameterDefinition> next, ParameterDefinition? select, ParameterDefinition? removed = null, SceneVariable? added = null) {
        if (_pending) return;
        _workspace.Checkpoint();
        if (removed != null && Document.Variables.FirstOrDefault(v => v.Id == removed.Id) is { } previous && previous != added)
            previous.IsExposed = false;
        if (added != null) added.IsExposed = true;
        Document.Parameters = next;
        _workspace.Checkpoint();
        if (select != null) Reveal(select);
        else Manage();
    }

    void Remove(ParameterRow row) {
        if (row.Definition is not { } old) {
            if (_emptyGroups.Remove(row.Group)) Filter();
            return;
        }
        int index = _definitions.IndexOf(old);
        var result = _definitions.RemoveAt(index);
        Commit(result, result.Count == 0 ? null : result[Math.Min(index, result.Count - 1)], old);
    }

    void OnToggleGroup(object? sender, RoutedEventArgs e) {
        if (sender is Control { DataContext: ParameterRow row }) Toggle(row);
    }

    void Toggle(ParameterRow row) {
        Rows.SelectedItem = row;
        if (row.Expanded) _collapsed.Add(row.Group);
        else _collapsed.Remove(row.Group);
        if (!string.IsNullOrEmpty(Search.Text)) Search.Clear();
        else Filter();
    }

    void OnNameDoubleTapped(object? sender, TappedEventArgs e) {
        if (sender is not Control { DataContext: ParameterRow row } || _finishRename != null) return;
        e.Handled = true;
        Rows.SelectedItem = row;
        if (row.IsCandidate) Accept();
        else Rename(row);
    }

    void OnValueDoubleTapped(object? sender, TappedEventArgs e) {
        if (sender is not Control { DataContext: ParameterRow row }) return;
        e.Handled = true;
        Rows.SelectedItem = row;
        OpenValue(row);
    }

    void OnLocateClick(object? sender, RoutedEventArgs e) {
        if (sender is not Control { DataContext: ParameterRow { Source: { } source } row }) return;
        e.Handled = true;
        Rows.SelectedItem = row;
        _locate(source);
    }

    void OnEditValueClick(object? sender, RoutedEventArgs e) {
        if (sender is not Control { DataContext: ParameterRow row }) return;
        e.Handled = true;
        Rows.SelectedItem = row;
        OpenValue(row);
    }

    void OnRemoveClick(object? sender, RoutedEventArgs e) {
        if (sender is not Control { DataContext: ParameterRow row }) return;
        e.Handled = true;
        Rows.SelectedItem = row;
        Remove(row);
    }

    void OpenValue(ParameterRow row) {
        if (row.IsGroup) Toggle(row);
        else if (row.Definition is not { } definition) Accept();
        else if (_resolved.TryGetValue(definition.Id, out _editing)) Open(Page.Edit);
        else Pick(definition.Id);
    }

    IEnumerable<string> Groups() => _definitions.Select(p => p.Group).Concat(_emptyGroups).Distinct();

    void NewGroup() {
        var groups = Groups().ToHashSet();
        string name = "新分组";
        for (int n = 2; groups.Contains(name); n++) name = $"新分组 {n}";
        _emptyGroups.Add(name);
        _selectedGroup = name;
        _selected = null;
        Manage();
        if (Current is { } row) Rename(row, true);
    }

    void Rename(ParameterRow row, bool creating = false) {
        Rows.SelectedItem = row;
        Rows.ScrollIntoView(Rows.SelectedIndex);
        Dispatcher.UIThread.Post(() => {
            if (!ReferenceEquals(Current, row) || _finishRename != null) return;
            var host = Rows.ContainerFromIndex(Rows.SelectedIndex)?.GetVisualDescendants().OfType<Grid>()
                .FirstOrDefault(g => g.Classes.Contains("nameHost"));
            if (host == null) return;
            var input = new TextBox { Text = row.Title, MinWidth = 0, MinHeight = 26, Padding = new Thickness(4, 2) };
            AutomationProperties.SetName(input, row.IsGroup ? "分组名称" : "参数名称");
            void Finish(bool save) {
                if (_finishRename == null) return;
                _finishRename = null;
                host.Children[0].IsVisible = true;
                host.Children.Remove(input);
                var text = input.Text?.Trim();
                if (!save || string.IsNullOrEmpty(text)) {
                    if (creating && _emptyGroups.Remove(row.Group) && !_refreshing) Filter();
                    return;
                }
                if (text == row.Title || _pending) return;
                if (row.Definition is { } old) {
                    var renamed = old with { Name = text };
                    Commit(_definitions.Replace(old, renamed), renamed);
                } else {
                    if (Groups().Contains(text)) { Status("分组名称已存在"); return; }
                    if (_collapsed.Remove(row.Group)) _collapsed.Add(text);
                    _selectedGroup = text;
                    if (_emptyGroups.Remove(row.Group)) {
                        _emptyGroups.Add(text);
                        Filter();
                    } else Commit(_definitions.ConvertAll(d => d.Group == row.Group ? d with { Group = text } : d), null);
                }
            }
            _finishRename = Finish;
            input.LostFocus += (_, _) => Finish(true);
            input.AddHandler(KeyDownEvent, (_, e) => {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                e.Handled = true;
                Finish(e.Key == Key.Enter);
                Rows.Focus();
            }, RoutingStrategies.Bubble);
            host.Children[0].IsVisible = false;
            host.Children.Add(input);
            input.Focus();
            input.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    void OnContext(object? sender, ContextRequestedEventArgs e) {
        if (_page != Page.Manage || _finishRename != null) return;
        bool pointer = e.TryGetPosition(Rows, out var point);
        if (pointer && Hit(point)?.DataContext is ParameterRow hit) Rows.SelectedItem = hit;
        if (Current is not { } row) return;
        e.Handled = true;
        var menu = new FAMenuFlyout();
        FAMenuFlyoutItem Command(string label, FluentGlyph icon, Action action, bool enabled = true) {
            var item = new FAMenuFlyoutItem {
                Text = label,
                IconSource = new FluentIconSource { Icon = icon },
                IsEnabled = enabled
            };
            item.Click += (_, _) => {
                menu.Hide();
                if (ReferenceEquals(Current, row)) action();
            };
            return item;
        }
        menu.Items.Add(Command("重命名", FluentGlyph.Rename, () => Rename(row)));
        if (row.Definition is { } definition) {
            if (row.Source is { } source) {
                menu.Items.Add(Command("编辑默认值…", FluentGlyph.Edit, () => OpenValue(row)));
                menu.Items.Add(Command("定位来源", FluentGlyph.Location, () => _locate(source)));
            }
            menu.Items.Add(Command(row.Source == null ? "修复来源…" : "更换来源…", FluentGlyph.ArrowSwap, () => Pick(definition.Id)));
            var move = new FAMenuFlyoutSubItem {
                Text = "移至分组",
                IconSource = new FluentIconSource { Icon = FluentGlyph.FolderArrowRight }
            };
            foreach (var group in Groups().Append("").Distinct()) {
                var targetGroup = group;
                var targetItem = new FAMenuFlyoutItem {
                    Text = ParameterRow.GroupTitle(targetGroup),
                    IconSource = new FluentIconSource { Icon = FluentGlyph.Folder },
                    IsEnabled = targetGroup != row.Group
                };
                targetItem.Click += (_, _) => {
                    menu.Hide();
                    if (ReferenceEquals(Current, row)) Move(definition, new(targetGroup));
                };
                move.Items.Add(targetItem);
            }
            menu.Items.Add(move);
            int index = _definitions.IndexOf(definition);
            int previous = _definitions.FindLastIndex(index, d => d.Id != definition.Id && d.Group == row.Group);
            int next = _definitions.FindIndex(index, d => d.Id != definition.Id && d.Group == row.Group);
            menu.Items.Add(Command("上移", FluentGlyph.ArrowUp, () => Move(definition, new(row.Group, _definitions[previous])), previous >= 0));
            menu.Items.Add(Command("下移", FluentGlyph.ArrowDown, () => Move(definition, new(row.Group, _definitions[next], true)), next >= 0));
            menu.Items.Add(new FAMenuFlyoutSeparator());
            menu.Items.Add(Command("取消公开", FluentGlyph.Delete, () => Remove(row)));
        } else {
            menu.Items.Add(Command(row.Expanded ? "折叠" : "展开",
                row.Expanded ? FluentGlyph.ChevronUp : FluentGlyph.ChevronDown, () => Toggle(row)));
            if (_emptyGroups.Contains(row.Group)) {
                menu.Items.Add(new FAMenuFlyoutSeparator());
                menu.Items.Add(Command("删除空分组", FluentGlyph.Delete, () => Remove(row)));
            }
        }
        menu.ShowAt(Rows, pointer);
    }

    void RenderPreview() {
        var preview = _preview = new ParameterPreview(Surface);
        PreviewHost.Child = preview;

        var summaryText = new TextBlock {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        summaryText.Bind(TextBlock.ForegroundProperty, summaryText.GetResourceObservable("TextFillColorSecondaryBrush"));
        var resetAll = new Button {
            Content = "全部重置",
            FontSize = 12,
            Padding = new Thickness(8, 3),
            MinHeight = 26,
            IsEnabled = false
        };
        Grid.SetColumn(resetAll, 1);
        var summaryBar = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 0, 0, 2),
            Children = { summaryText, resetAll }
        };
        var summaryDivider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 2) };
        summaryDivider.Bind(Border.BackgroundProperty, summaryDivider.GetResourceObservable("DividerStrokeColorDefaultBrush"));
        Editors.Children.Add(summaryBar);
        Editors.Children.Add(summaryDivider);

        var modified = new HashSet<Guid>();
        var resetActions = new List<Action>();
        void UpdateSummary() {
            int count = modified.Count;
            summaryText.Text = count == 0 ? "尚未调整参数" : $"已试用调整 {count} 项";
            resetAll.IsEnabled = count > 0;
        }
        resetAll.Click += (_, _) => {
            if (_preview != preview) return;
            foreach (var reset in resetActions) reset();
        };
        UpdateSummary();

        var groups = _resolved.Values.GroupBy(p => p.Group).ToList();
        bool showGroupHeadings = groups.Count > 1;
        foreach (var group in groups) {
            if (group.Key.Length > 0 || showGroupHeadings) {
                var heading = new TextBlock {
                    Text = ParameterRow.GroupTitle(group.Key),
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                heading.Bind(TextBlock.ForegroundProperty, heading.GetResourceObservable("TextFillColorSecondaryBrush"));
                Editors.Children.Add(heading);
            }
            foreach (var parameter in group) {
                var initial = parameter.DefaultValue;
                var current = _previewValues.TryGetValue(parameter.Id, out var saved) ? saved : initial;
                bool isModified = current != initial;
                var dot = new Border {
                    Width = 6,
                    Height = 6,
                    CornerRadius = new CornerRadius(3),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsVisible = isModified
                };
                dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable("AccentFillColorDefaultBrush"));
                ToolTip.SetTip(dot, "已偏离默认值");

                var label = new TextBlock {
                    Text = parameter.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeight.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var unit = parameter.Descriptor.Unit;
                ToolTip.SetTip(label, string.IsNullOrEmpty(unit) ? parameter.Source.Path : $"{parameter.Source.Path} · 单位 {unit}");

                var nameGroup = new StackPanel {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { dot, label }
                };

                var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                if (parameter.HasDrivers)
                    trailing.Children.Add(CreateFxBadge("此参数受驱动器控制，修改的是其基础值"));

                var reset = new Button { Content = "重置", FontSize = 11.5, Padding = new Thickness(7, 2), MinHeight = 24, IsEnabled = isModified };
                trailing.Children.Add(reset);

                if (isModified) {
                    modified.Add(parameter.Id);
                    preview.Set(parameter.Id, current);
                    UpdateSummary();
                }

                var (editor, sync) = parameter.CreateEditor(current, value => {
                    if (_preview != preview) return;
                    bool changed = value != initial;
                    dot.IsVisible = reset.IsEnabled = changed;
                    if (changed) {
                        modified.Add(parameter.Id);
                        _previewValues[parameter.Id] = value;
                        preview.Set(parameter.Id, value);
                    } else {
                        modified.Remove(parameter.Id);
                        _previewValues.Remove(parameter.Id);
                        preview.Reset(parameter.Id);
                    }
                    UpdateSummary();
                }, Surface.Root.Services);
                AutomationProperties.SetName(editor, parameter.Name);

                void ResetItem() {
                    if (!modified.Remove(parameter.Id)) return;
                    _previewValues.Remove(parameter.Id);
                    sync(initial);
                    preview.Reset(parameter.Id);
                    dot.IsVisible = reset.IsEnabled = false;
                    UpdateSummary();
                }
                reset.Click += (_, _) => ResetItem();
                resetActions.Add(ResetItem);

                Grid.SetColumn(trailing, 1);
                Editors.Children.Add(new Grid {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 6,
                    Children = { nameGroup, trailing }
                });
                Editors.Children.Add(editor);
            }
        }
    }

    readonly record struct Destination(string Group, ParameterDefinition? Anchor = null, bool After = false);
    IPointer? _pointer;
    ParameterDefinition? _dragged;
    ListBoxItem? _draggedItem;
    ListBoxItem? _dropGroupItem;
    Point _dragOrigin;
    Point _lastDragPoint;
    bool _dragStarted;
    DispatcherTimer? _autoScroll;

    void ClearDropHighlight() {
        if (_dropGroupItem != null) {
            _dropGroupItem.Classes.Remove("emptyGroupDrop");
            _dropGroupItem = null;
        }
    }

    static ImmutableList<ParameterDefinition> Insert(ImmutableList<ParameterDefinition> list, ParameterDefinition item, Destination destination) {
        int index = destination.Anchor is { } anchor ? list.IndexOf(anchor) + (destination.After ? 1 : 0) : list.FindLastIndex(d => d.Group == destination.Group) + 1;
        if (destination.Anchor == null && index == 0) index = list.Count;
        return list.Insert(index, item);
    }

    void Move(ParameterDefinition old, Destination destination) {
        if (old == destination.Anchor || !_definitions.Contains(old)) return;
        var item = old.Group == destination.Group ? old : old with { Group = destination.Group };
        // Existing documents may interleave groups. Moving the first row of a group
        // must not change that group's position relative to the others.
        var grouped = _definitions.GroupBy(d => d.Group).SelectMany(g => g).ToImmutableList();
        var next = Insert(grouped.Remove(old), item, destination);
        if (!grouped.SequenceEqual(next)) Commit(next, item);
    }

    ListBoxItem? Hit(Point point) => (Rows.InputHitTest(point) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    Destination? Mark(Point point) {
        Insertion.IsVisible = false;
        ClearDropHighlight();
        if (Hit(point) is not { DataContext: ParameterRow row } item || item.TranslatePoint(default, Rows) is not { } origin) return null;
        if (row.IsGroup) {
            var anchor = _definitions.Find(d => d.Group == row.Group);
            if (anchor == null) {
                item.Classes.Add("emptyGroupDrop");
                _dropGroupItem = item;
            } else {
                double groupY = origin.Y + item.Bounds.Height;
                Insertion.Margin = new Thickness(0, Math.Max(0, groupY - 1), 0, 0);
                Insertion.IsVisible = true;
            }
            return new(row.Group, anchor);
        }
        bool after = point.Y > origin.Y + item.Bounds.Height / 2;
        double y = origin.Y + (after ? item.Bounds.Height : 0);
        Insertion.Margin = new Thickness(0, Math.Max(0, y - 1), 0, 0);
        Insertion.IsVisible = true;
        return new(row.Group, row.Definition, after);
    }

    void OnGripPressed(object? sender, PointerPressedEventArgs e) {
        if (sender is not Control control || control.DataContext is not ParameterRow { Definition: { } definition } row ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Rows.SelectedItem = row;
        e.Pointer.Capture(this);
        if (e.Pointer.Captured == this) {
            _pointer = e.Pointer;
            _dragged = definition;
            _dragOrigin = _lastDragPoint = e.GetPosition(Rows);
            _dragStarted = false;
            _draggedItem = control.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        }
        e.Handled = true;
    }

    void StartAutoScroll() {
        _autoScroll ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _autoScroll.Tick -= OnAutoScrollTick;
        _autoScroll.Tick += OnAutoScrollTick;
        _autoScroll.Start();
    }

    void StopAutoScroll() {
        if (_autoScroll == null) return;
        _autoScroll.Stop();
        _autoScroll.Tick -= OnAutoScrollTick;
    }

    void OnAutoScrollTick(object? sender, EventArgs e) {
        if (!_dragStarted || Rows.FindDescendantOfType<ScrollViewer>() is not { } scroll)
            return;
        const double edge = 28;
        const double step = 14;
        double delta = _lastDragPoint.Y < edge ? -step
            : _lastDragPoint.Y > Rows.Bounds.Height - edge ? step : 0;
        if (delta == 0)
            return;
        double max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        double next = Math.Clamp(scroll.Offset.Y + delta, 0, max);
        if (Math.Abs(next - scroll.Offset.Y) > 0.5)
            scroll.Offset = new Vector(scroll.Offset.X, next);
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer) return;
        _lastDragPoint = e.GetPosition(Rows);
        if (!_dragStarted) {
            if (Point.Distance(_lastDragPoint, _dragOrigin) < 4)
                return;
            _dragStarted = true;
            if (_draggedItem != null) _draggedItem.Opacity = 0.45;
            StartAutoScroll();
        }
        Mark(_lastDragPoint);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        var destination = _dragStarted ? Mark(e.GetPosition(Rows)) : null;
        var old = _dragged;
        e.Pointer.Capture(null);
        if (old != null && destination is { } drop) Move(old, drop);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        base.OnPointerCaptureLost(e);
        if (_pointer != e.Pointer) return;
        StopAutoScroll();
        Insertion.IsVisible = false;
        ClearDropHighlight();
        if (_draggedItem != null) {
            _draggedItem.Opacity = 1;
            _draggedItem = null;
        }
        _pointer = null;
        _dragged = null;
        _dragStarted = false;
    }

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginResizeDrag(WindowEdge.SouthEast, e);
    }
}
