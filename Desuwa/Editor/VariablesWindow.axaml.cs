using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

public partial class VariablesWindow : Window {
    EditorWorkspace _workspace = null!;
    SceneSurface _surface = null!;
    SceneObserver _observer = null!;
    EditorOverrideController? _overrides;
    VariableCollection Variables => _surface.Document.Variables;
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly Dictionary<SceneVariable, VariableRow> _rows = [];
    readonly List<Button> _headers = [];
    readonly HashSet<string> _collapsed = [];
    readonly HashSet<Guid> _visibleSignals = [];
    IDisposable? _watch;
    bool _watchDirty;
    bool _referencesDirty = true;

    public VariablesWindow() => InitializeComponent();

    internal void ShowFor(EditorWorkspace workspace, Window owner, EditorOverrideController? overrides = null) {
        _workspace = workspace;
        _surface = workspace.ActiveLayer.Surface;
        _overrides = overrides;
        foreach (var type in _surface.Registry.ResourceConstraints) {
            var item = new FAMenuFlyoutItem {
                Text = $"{type.Name}变量",
                IconSource = new FluentIconSource { Icon = ResourceIcon(type) }
            };
            item.Click += (_, _) => AddVariable(DriverValueKind.Resource, resource: type);
            ((FAMenuFlyout)AddButton.Flyout!).Items.Add(item);
        }
        if (workspace.EditingPrefab) {
            Heading.Text = "预置变量";
            Title = "Desuwa · 预置变量";
        }
        Dismiss.Click += (_, _) => Close();
        Search.TextChanging += (_, _) => {
            ClearSearch.IsVisible = !string.IsNullOrEmpty(Search.Text);
            LayoutRows();
        };
        ClearSearch.Click += (_, _) => {
            Search.Clear();
            Search.Focus();
        };
        KeyDown += (_, e) => {
            if (e.Handled) return;
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control) {
                Search.Focus();
                Search.SelectAll();
                e.Handled = true;
            } else if (e.Key == Key.Escape) {
                e.Handled = true;
                if (!string.IsNullOrEmpty(Search.Text)) Search.Clear();
                else Close();
            }
        };
        Variables.CollectionChanged += OnCollectionChanged;
        _surface.VariableOverrides.Changed += OnVariableOverridesChanged;
        _observer = new SceneObserver(_surface.Document, () => _referencesDirty = true);
        _poll.Tick += OnPollTick;
        Closed += OnClosed;
        SyncRows();
        OnPollTick(null, EventArgs.Empty);
        _poll.Start();
        this.ShowBeside(owner);
    }

    void OnClosed(object? sender, EventArgs e) {
        _poll.Stop();
        _poll.Tick -= OnPollTick;
        _observer.Dispose();
        _watch?.Dispose();
        Variables.CollectionChanged -= OnCollectionChanged;
        _surface.VariableOverrides.Changed -= OnVariableOverridesChanged;
        foreach (var row in _rows.Values)
            row.Dispose();
        _rows.Clear();
    }

    void OnPollTick(object? sender, EventArgs e) {
        if (_referencesDirty) {
            _referencesDirty = false;
            _observer.Arm();
            var counts = Variables.CountReferences(_surface.Registry);
            bool unknown = Variables.HasUnknownReferences();
            foreach (var (variable, row) in _rows)
                row.SetReferences(counts.GetValueOrDefault(variable.Id), unknown);
        }
        if (_watchDirty) {
            _watchDirty = false;
            var previous = _watch;
            _watch = _visibleSignals.Count > 0 ? _surface.WatchVariables(_visibleSignals) : null;
            previous?.Dispose();
        }
        if (_watch != null)
            foreach (var row in _rows.Values)
                row.Sample();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncRows();

    void OnVariableOverridesChanged(Guid? id) {
        if (id is { } target) {
            foreach (var (variable, row) in _rows) {
                if (variable.Id == target) {
                    row.UpdateOverrideBar();
                    break;
                }
            }
            return;
        }
        foreach (var row in _rows.Values)
            row.UpdateOverrideBar();
    }

    // Adding a source from an open driver menu must not detach its anchor.
    void SyncRows() {
        var current = Variables.ToHashSet();
        foreach (var (variable, row) in _rows) {
            if (current.Contains(variable)) continue;
            _rows.Remove(variable);
            _watchDirty |= _visibleSignals.Remove(variable.Id);
            row.Dispose();
            VariableList.Children.Remove(row.Root);
        }
        foreach (var variable in Variables)
            if (!_rows.ContainsKey(variable))
                _rows.Add(variable, new VariableRow(this, variable));
        LayoutRows();
    }

    void LayoutRows() {
        string filter = Search.Text?.Trim() ?? string.Empty;
        var children = VariableList.Children;
        foreach (var header in _headers)
            children.Remove(header);
        _headers.Clear();
        int index = 0;
        bool found = false;
        var groups = Variables.ToLookup(v => _rows[v].Group);
        foreach (var group in groups) {
            string key = group.Key;
            bool collapsed = filter.Length == 0 && (key.Length > 0 || groups.Count > 1) && _collapsed.Contains(key);
            Button? heading = null;
            if (key.Length > 0 || groups.Count > 1) {
                var chevron = new FluentIcon {
                    Icon = collapsed ? FluentGlyph.ChevronRight : FluentGlyph.ChevronDown,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                chevron.Bind(ForegroundProperty, chevron.GetResourceObservable("TextFillColorSecondaryBrush"));
                var title = new TextBlock {
                    Text = key.Length == 0 ? "未分组" : key,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("TextFillColorSecondaryBrush"));
                var count = new TextBlock {
                    Text = group.Count().ToString(),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                };
                count.Bind(TextBlock.ForegroundProperty, count.GetResourceObservable("TextFillColorTertiaryBrush"));

                var rowContent = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
                Grid.SetColumn(title, 1);
                Grid.SetColumn(count, 2);
                rowContent.Children.Add(chevron);
                rowContent.Children.Add(title);
                rowContent.Children.Add(count);

                heading = new Button {
                    Content = rowContent,
                    MinHeight = 26,
                    Padding = new Thickness(6, 2),
                    Margin = new Thickness(0, index == 0 ? 0 : 4, 0, 0),
                    IsEnabled = filter.Length == 0,
                    IsVisible = false
                };
                heading.Classes.Add("driverAction");
                heading.Click += (_, _) => {
                    if (!_collapsed.Add(key)) _collapsed.Remove(key);
                    LayoutRows();
                };
                _headers.Add(heading);
                children.Insert(index++, heading);
            }
            foreach (var variable in group) {
                var row = _rows[variable];
                if (row.Root.Parent == null) children.Insert(index, row.Root);
                else if (children[index] != row.Root) children.Move(children.IndexOf(row.Root), index);
                index++;
                bool matches = variable.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    DriverMath.KindLabel(variable.Kind).Contains(filter, StringComparison.OrdinalIgnoreCase);
                if (matches && heading != null) heading.IsVisible = true;
                found |= matches;
                row.Root.IsVisible = matches && !collapsed;
                row.UpdateWatch();
            }
        }
        EmptyHint.IsVisible = !found;
        if (!found) EmptyHint.Text = Variables.Count == 0 ? "还没有变量，点右上角新建" : "没有匹配项";
    }

    internal void Locate(SceneVariable variable, ParameterSource source) {
        Activate();
        Reveal(variable, false);
        if (source.Model is Driver)
            Dispatcher.UIThread.Post(() => {
                if (_rows.TryGetValue(variable, out var row)) row.Locate(source);
            }, DispatcherPriority.Loaded);
    }

    void Reveal(SceneVariable variable, bool rename) {
        var row = _rows[variable];
        _collapsed.Remove(row.Group);
        if (string.IsNullOrEmpty(Search.Text)) LayoutRows();
        else Search.Clear();
        Dispatcher.UIThread.Post(() => {
            if (!_rows.ContainsKey(variable)) return;
            row.Root.BringIntoView();
            if (rename) row.BeginRename();
            else row.FocusName();
        }, DispatcherPriority.Loaded);
    }

    static FluentGlyph ResourceIcon(ResourceConstraint? constraint) => constraint?.Member != null ? FluentGlyph.Folder : constraint?.Id switch {
        "image" => FluentGlyph.Image, "video" => FluentGlyph.Video, _ => FluentGlyph.Document
    };

    void AddVariable(DriverValueKind kind, SceneVariable? copy = null, ResourceConstraint? resource = null) {
        string prefix = copy != null ? $"{copy.Name} 副本" : kind switch {
            DriverValueKind.Bool => "开关", DriverValueKind.Color => "颜色",
            DriverValueKind.Resource => resource!.Name,
            DriverValueKind.String => "文本", DriverValueKind.Vector2 => "向量", _ => "变量"
        };
        int suffix = Variables.Count + 1;
        string name;
        do name = $"{prefix} {suffix++}";
        while (Variables.Any(v => v.Name == name));
        var variable = new SceneVariable { Name = name, Kind = kind, DisplayScale = copy?.DisplayScale ?? 1 };
        if (resource != null) variable.Value = DriverValue.FromResource(resource, null);
        if (copy != null) {
            variable.Value = copy.Value;
            variable.Unit = copy.Unit;
            variable.Min = copy.Min;
            variable.Max = copy.Max;
            variable.Clamp = copy.Clamp;
            variable.IsExposed = false;
            DriverTree.Copy(copy.Drivers, variable.Drivers, _surface.Registry);
        }
        _workspace.Checkpoint();
        Variables.Add(variable);
        _workspace.Checkpoint();
        Reveal(variable, true);
    }

    void OnAddNumber(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.Number);
    void OnAddVector(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.Vector2);
    void OnAddBool(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.Bool);
    void OnAddColor(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.Color);
    void OnAddString(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.String);

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }

    void ShowUsages(SceneVariable variable, Button target) {
        var menu = new FAMenuFlyout();
        if (Variables.HasUnknownReferences())
            menu.Items.Add(new FAMenuFlyoutItem { Text = "存在缺失来源，引用统计可能不完整", IsEnabled = false });
        Variables.VisitReferences(_surface.Registry, (id, model, element, slotId) => {
            if (id != variable.Id) return;
            var item = new FAMenuFlyoutItem();
            if (model is SceneVariable source) {
                item.Text = $"变量 · {source.Name}";
                item.IconSource = new FluentIconSource { Icon = FluentGlyph.Braces };
                item.Click += (_, _) => Reveal(source, false);
            } else if (element != null) {
                string section = model switch {
                    Modifier modifier => _surface.Registry.ModifierName(modifier),
                    Arrangement => "布局", Placement => "位置与尺寸", _ => "组件"
                };
                string label = slotId;
                if (model is IPrefabInstance pe && PrefabParameters.TryParseVariableId(slotId, out var varId)) {
                    var prefab = _surface.Services.Get<IPrefabResolver>()?.Resolve(pe.PrefabId);
                    if (model is PrefabModifier)
                        section = prefab?.Name ?? "缺失修饰器预置";
                    label = prefab?.ResolveParameters(_surface.Registry).FirstOrDefault(p => p.Id == varId)?.Name ?? "预置参数";
                } else if (model is not Placement) {
                    var entry = _surface.Registry[model.GetType()];
                    label = entry.GetDriverSlots().FirstOrDefault(slot => slot.Id == slotId)?.Label ?? slotId;
                }
                item.Text = $"{element.Name} · {section} · {label}";
                item.IconSource = new FluentIconSource { Icon = FluentGlyph.Link };
                item.Click += (_, _) => {
                    _workspace.Select(element, false);
                    if (Owner is Window tools) tools.Activate();
                };
            }
            menu.Items.Add(item);
        });
        if (menu.Items.Count > 0) menu.ShowAt(target);
    }

    sealed class VariableRow : IDisposable {
        readonly VariablesWindow _window;
        readonly SceneVariable _variable;
        readonly DriverSlot[] _slots;
        readonly DriverSlotButton _driver;
        readonly Button _references = new();
        readonly TextBlock _name = new() {
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        readonly Grid _nameHost = new() { Focusable = true, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _output = new() {
            FontSize = 11,
            FontFamily = new FontFamily("Consolas"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        readonly DriverSparkline? _spark;
        readonly Border? _colorLiveSwatch;
        readonly Border _liveCard;
        readonly FluentIcon _kindIcon;
        readonly Border _overrideBar;
        readonly Border? _overrideSwatch;
        readonly TextBlock _overrideText;
        readonly Button _overrideEye;
        readonly FluentIcon _overrideEyeIcon;
        readonly Decorator _editorHost = new();
        readonly bool _stackedEditor;
        Control _editor;
        TextBox? _colorHex;
        ColorPicker? _colorPicker;
        DriverValue? _previous;
        bool _updating;
        int _count = -1;
        bool _unknown;

        internal Border Root { get; } = new() { Padding = new Thickness(8, 7) };
        internal string Group { get; private set; } = string.Empty;

        internal VariableRow(VariablesWindow window, SceneVariable variable) {
            _window = window;
            _variable = variable;
            _slots = [variable.CreateSlot()];
            _stackedEditor = variable.Kind is DriverValueKind.Vector2 or DriverValueKind.Color or DriverValueKind.Resource;
            Root.Classes.Add("driverCard");
            FieldHost.Identify(Root, variable, null);

            _driver = new DriverSlotButton(variable, _slots, window._surface, window._workspace, allowHostSources: false, showBadgeCount: true);

            var gripIcon = new FluentIcon { Icon = FluentGlyph.ReOrderDotsVertical, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            gripIcon.Classes.Add("dragGrip");
            var grip = new Border {
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.SizeAll),
                Padding = new Thickness(0, 2, 2, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = gripIcon
            };
            ToolTip.SetTip(grip, "拖到属性上绑定");
            grip.PointerPressed += async (_, e) => {
                if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                Root.Opacity = 0.45;
                try {
                    await VariableDrag.StartAsync(e, window._surface.Document, variable);
                } finally {
                    Root.Opacity = 1;
                }
            };

            var kindIcon = _kindIcon = new FluentIcon {
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            kindIcon.Bind(ForegroundProperty, kindIcon.GetResourceObservable("TextFillColorSecondaryBrush"));
            UpdateExposeState();

            _nameHost.Children.Add(_name);
            _nameHost.DoubleTapped += (_, e) => { e.Handled = true; BeginRename(); };
            _nameHost.KeyDown += (_, e) => {
                if (e.Key != Key.F2) return;
                e.Handled = true;
                BeginRename();
            };
            UpdateName();

            _editor = MountEditor();

            _references.Classes.Add("refBadge");
            _references.IsVisible = false;
            _references.Click += (_, _) => window.ShowUsages(variable, _references);
            ToolTip.SetTip(_references, "查看引用位置");

            var more = new Button { Content = new FluentIcon { Icon = FluentGlyph.MoreHorizontal, FontSize = 15 } };
            more.Classes.Add("tool");
            more.Width = 28;
            more.Height = 28;
            ToolTip.SetTip(more, "变量操作");

            var menu = new FAMenuFlyout();
            FAMenuFlyoutItem Add(string text, FluentGlyph icon, Action action) {
                var item = new FAMenuFlyoutItem { Text = text, IconSource = new FluentIconSource { Icon = icon } };
                item.Click += (_, _) => { menu.Hide(); action(); };
                menu.Items.Add(item);
                return item;
            }
            Add("重命名 / 分组", FluentGlyph.Tag, BeginRename);
            if (variable.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
                Add("范围与单位…", FluentGlyph.Options, () => OpenRangeFlyout(more));
            var exposeItem = Add("公开为参数", FluentGlyph.Globe,
                () => ParametersWindow.ToggleVariable(window._workspace, variable));
            var parameterItem = Add("公开并配置…", FluentGlyph.Globe, () => window._workspace.ShowParameters(variable, SceneVariable.ValueTarget));
            Add("复制", FluentGlyph.Copy, () => window.AddVariable(variable.Kind, variable));
            var overrideSep = new FAMenuFlyoutSeparator();
            menu.Items.Add(overrideSep);
            var adoptOverride = Add("采纳覆盖值为默认值", FluentGlyph.Checkmark, () => {
                if (!TryGetActiveOverride(out var ov)) return;
                window._workspace.Checkpoint();
                variable.Value = ov;
                window._workspace.Checkpoint();
                window._overrides?.Remove(variable.Id);
            });
            var clearOverride = Add("清除覆盖", FluentGlyph.ArrowReset, () => {
                if (!TryGetActiveOverride(out _)) return;
                window._overrides?.Remove(variable.Id);
            });
            menu.Items.Add(new FAMenuFlyoutSeparator());
            var delete = Add("删除", FluentGlyph.Delete, () => {
                if (window.Variables.CountReferences(window._surface.Registry).ContainsKey(variable.Id)) return;
                window._workspace.Checkpoint();
                if (window._workspace.EditingModifierPrefab && variable.IsExposed) {
                    var document = window._surface.Document;
                    document.Parameters = document.Parameters.RemoveAll(p => p.Id == variable.Id);
                }
                window.Variables.Remove(variable);
                window._workspace.Checkpoint();
            });
            menu.Opening += (_, _) => {
                exposeItem.Text = variable.IsExposed ? "取消公开" : "公开为参数";
                parameterItem.Text = variable.IsExposed ? "在公开参数中定位…" : "公开并配置…";
                parameterItem.IconSource = new FluentIconSource {
                    Icon = variable.IsExposed ? FluentGlyph.Location : FluentGlyph.Globe
                };
                bool hasOverride = TryGetActiveOverride(out _);
                overrideSep.IsVisible = adoptOverride.IsVisible = clearOverride.IsVisible = hasOverride;
                bool used = window.Variables.CountReferences(window._surface.Registry).ContainsKey(variable.Id);
                delete.IsEnabled = !used;
                delete.Text = used ? "删除（仍有引用）" : window.Variables.HasUnknownReferences() ? "删除（可能有未知引用）" : "删除";
            };
            more.Flyout = menu;
            Root.ContextFlyout = menu;

            var mainRow = new Grid {
                ColumnDefinitions = new ColumnDefinitions(_stackedEditor ? "Auto,Auto,*,Auto,Auto,Auto" : "Auto,Auto,*,1.05*,Auto,Auto,Auto"),
                ColumnSpacing = 6
            };
            Control[] controls = _stackedEditor
                ? [grip, kindIcon, _nameHost, _driver, _references, more]
                : [grip, kindIcon, _nameHost, _editorHost, _driver, _references, more];
            for (int i = 0; i < controls.Length; i++) {
                Grid.SetColumn(controls[i], i);
                mainRow.Children.Add(controls[i]);
            }

            _output.Bind(TextBlock.ForegroundProperty, _output.GetResourceObservable("TextFillColorSecondaryBrush"));
            _output.MaxWidth = 140;
            var liveGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            if (variable.Kind is DriverValueKind.Number or DriverValueKind.Bool or DriverValueKind.Vector2) {
                _spark = new DriverSparkline { Height = variable.Kind == DriverValueKind.Vector2 ? 42 : 20 };
                liveGrid.Children.Add(_spark);
            } else if (variable.Kind == DriverValueKind.Color) {
                _colorLiveSwatch = DriverSlotButton.CreateColorSwatch(double.NaN, 16, 4);
                _colorLiveSwatch.HorizontalAlignment = HorizontalAlignment.Stretch;
                DriverSlotButton.SetSwatchColor(_colorLiveSwatch, variable.Value.AsColor());
                liveGrid.Children.Add(_colorLiveSwatch);
            }
            Grid.SetColumn(_output, 1);
            liveGrid.Children.Add(_output);

            _liveCard = new Border {
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(8, 4),
                CornerRadius = new CornerRadius(4),
                Child = liveGrid
            };
            _liveCard.Bind(Border.BackgroundProperty, _liveCard.GetResourceObservable("ControlFillColorDefaultBrush"));

            _overrideText = new TextBlock {
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _overrideText.Bind(TextBlock.ForegroundProperty, _overrideText.GetResourceObservable("TextFillColorSecondaryBrush"));
            _overrideEyeIcon = new FluentIcon { Icon = FluentGlyph.Eye, FontSize = 13 };
            _overrideEye = new Button {
                Content = _overrideEyeIcon,
                Width = 24,
                Height = 22,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _overrideEye.Classes.Add("tool");
            _overrideEye.Click += (_, _) => {
                bool nextBypass = !window._surface.IsVariableOverrideBypassed(variable.Id);
                window._workspace.SetVariableOverrideBypass(variable.Id, nextBypass);
                UpdateOverrideBar();
                _previous = null;
                Sample();
            };
            var overrideArrow = new TextBlock {
                Text = "→ 基础值",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            overrideArrow.Bind(TextBlock.ForegroundProperty, overrideArrow.GetResourceObservable("TextFillColorTertiaryBrush"));
            var overrideRow = new StackPanel {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (variable.Kind == DriverValueKind.Color) {
                _overrideSwatch = DriverSlotButton.CreateColorSwatch(14, 14, 3);
                _overrideSwatch.VerticalAlignment = VerticalAlignment.Center;
                overrideRow.Children.Add(_overrideSwatch);
            }
            overrideRow.Children.Add(_overrideText);
            overrideRow.Children.Add(_overrideEye);
            overrideRow.Children.Add(overrideArrow);
            _overrideBar = new Border {
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(8, 3),
                CornerRadius = new CornerRadius(4),
                IsVisible = false,
                Child = overrideRow
            };
            _overrideBar.Bind(Border.BackgroundProperty, _overrideBar.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            UpdateOverrideBar();

            var cardBody = new StackPanel();
            cardBody.Children.Add(mainRow);
            if (_stackedEditor) {
                _editorHost.Margin = new Thickness(0, 6, 0, 0);
                cardBody.Children.Add(_editorHost);
            }
            cardBody.Children.Add(_overrideBar);
            cardBody.Children.Add(_liveCard);
            Root.Child = cardBody;
            variable.PropertyChanged += OnPropertyChanged;
            variable.Drivers.Changed += UpdateWatch;
        }

        Control MountEditor() {
            var editor = _editor = CreateEditor();
            _editorHost.Child = editor;
            _driver.AttachField(editor);
            editor.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(editor, $"{DriverMath.KindLabel(_variable.Kind)}基础值");
            ToolTip.SetTip(editor, $"基础值 {_variable.Unit}".Trim());
            UpdateEditor();
            return editor;
        }

        void OpenRangeFlyout(Control anchor) {
            var unit = new TextBox { Text = _variable.Unit, PlaceholderText = "如 px、%、°", MinWidth = 0 };
            var clamp = new ToggleSwitch { IsChecked = _variable.Clamp, OnContent = "启用", OffContent = "不限" };
            var minBox = new ScrubNumber {
                Label = "最小",
                Minimum = double.NegativeInfinity, Maximum = double.PositiveInfinity,
                SmallChange = 1, LargeChange = 10, DragStep = 1, Format = "0.###", ShowFill = false,
                Value = _variable.Min * _variable.DisplayScale, IsEnabled = _variable.Clamp
            };
            var maxBox = new ScrubNumber {
                Label = "最大",
                Minimum = double.NegativeInfinity, Maximum = double.PositiveInfinity,
                SmallChange = 1, LargeChange = 10, DragStep = 1, Format = "0.###", ShowFill = false,
                Value = _variable.Max * _variable.DisplayScale, IsEnabled = _variable.Clamp
            };

            void Commit() {
                _window._workspace.Checkpoint();
                _variable.Unit = unit.Text?.Trim() ?? string.Empty;
                double low = Math.Min(minBox.Value, maxBox.Value) / _variable.DisplayScale;
                double high = Math.Max(minBox.Value, maxBox.Value) / _variable.DisplayScale;
                if (high <= low) high = low + 1;
                _variable.Min = low;
                _variable.Max = high;
                _variable.Clamp = clamp.IsChecked == true;
                if (_variable.Clamp) {
                    if (_variable.Kind == DriverValueKind.Vector2) {
                        var v = _variable.Value.AsVector();
                        _variable.Value = DriverValue.FromVector(new(Math.Clamp(v.X, low, high), Math.Clamp(v.Y, low, high)));
                    } else if (_variable.Kind == DriverValueKind.Number) {
                        _variable.Value = DriverValue.FromNumber(Math.Clamp(_variable.Value.AsNumber(), low, high));
                    }
                }
                _window._workspace.Checkpoint();
            }

            clamp.IsCheckedChanged += (_, _) => minBox.IsEnabled = maxBox.IsEnabled = clamp.IsChecked == true;
            var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            var done = new Button { Content = "应用", HorizontalAlignment = HorizontalAlignment.Right };
            done.Classes.Add("accent");
            done.Click += (_, _) => { Commit(); flyout.Hide(); };

            Grid Row(string label, Control control) {
                var text = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("TextFillColorSecondaryBrush"));
                Grid.SetColumn(control, 1);
                return new Grid { ColumnDefinitions = new ColumnDefinitions("56,*"), ColumnSpacing = 8, Children = { text, control } };
            }

            var boundsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6 };
            Grid.SetColumn(maxBox, 1);
            boundsRow.Children.Add(minBox);
            boundsRow.Children.Add(maxBox);

            flyout.Content = new StackPanel {
                Width = 248, Spacing = 8,
                Children = {
                    new TextBlock { Text = "范围与单位", FontSize = 13, FontWeight = FontWeight.SemiBold },
                    Row("单位", unit),
                    Row("限制范围", clamp),
                    boundsRow,
                    done
                }
            };
            flyout.ShowAt(anchor);
        }

        void UpdateName() {
            string full = _variable.Name;
            int split = full.LastIndexOf('/');
            Group = split > 0 && split < full.Length - 1 ? full[..split].Trim() : string.Empty;
            _name.Text = Group.Length == 0 ? full : full[(split + 1)..].Trim();
            ToolTip.SetTip(_nameHost, $"{full} · {DriverMath.KindLabel(_variable.Kind)}{(_variable.IsExposed ? " · 已公开为参数" : string.Empty)}\n双击或 F2 重命名，可用「分组/名称」");
            AutomationProperties.SetName(_nameHost, _variable.IsExposed ? $"{full}（已公开）" : full);
        }

        void UpdateExposeState() {
            _kindIcon.Icon = _variable.IsExposed ? FluentGlyph.Globe : _variable.Kind switch {
                DriverValueKind.Vector2 => FluentGlyph.ArrowMove,
                DriverValueKind.Bool => FluentGlyph.ToggleRight,
                DriverValueKind.Color => FluentGlyph.Color,
                DriverValueKind.String => FluentGlyph.TextT,
                DriverValueKind.Resource => ResourceIcon(_variable.Value.Constraint),
                _ => FluentGlyph.NumberSymbol
            };
            var tip = _variable.IsExposed ? $"已公开为参数 · {DriverMath.KindLabel(_variable.Kind)}" : DriverMath.KindLabel(_variable.Kind);
            ToolTip.SetTip(_kindIcon, tip);
            AutomationProperties.SetName(_kindIcon, tip);
        }

        bool TryGetActiveOverride(out DriverValue value) {
            if (_variable.IsExposed &&
                _window._surface.VariableOverrides.TryGetSignal(_variable.Id, out value) &&
                value.SameType(_variable.Value))
                return true;
            value = default;
            return false;
        }

        internal void UpdateOverrideBar() {
            if (!TryGetActiveOverride(out var ov)) {
                _overrideBar.IsVisible = false;
                return;
            }
            _overrideBar.IsVisible = true;
            bool bypassed = _window._surface.IsVariableOverrideBypassed(_variable.Id);
            if (_overrideSwatch != null && ov.Kind == DriverValueKind.Color)
                DriverSlotButton.SetSwatchColor(_overrideSwatch, ov.AsColor());
            var formatted = ov.Kind switch {
                DriverValueKind.Number => $"{(ov.AsNumber() * _variable.DisplayScale):0.##}{_variable.Unit}",
                DriverValueKind.Vector2 => $"{ov.FormatVector(_variable.DisplayScale)}{_variable.Unit}",
                DriverValueKind.Bool => ov.AsBool() ? "开" : "关",
                DriverValueKind.Color => DriverValue.FormatColor(ov.AsColor()),
                _ => ov.AsString()
            };
            _overrideText.Text = bypassed ? $"已忽略覆盖: {formatted}" : $"已覆盖: {formatted}";
            _overrideText.Opacity = bypassed ? 0.6 : 1.0;
            _overrideEyeIcon.Icon = bypassed ? FluentGlyph.EyeOff : FluentGlyph.Eye;
            var iconResource = bypassed ? "TextFillColorSecondaryBrush" : "AccentTextFillColorPrimaryBrush";
            _overrideEyeIcon.Bind(ForegroundProperty, _overrideEyeIcon.GetResourceObservable(iconResource));
            var tip = bypassed ? "正在按基础值预览，点击恢复覆盖值" : "正在按壁纸库覆盖值渲染，点击临时按基础值预览";
            ToolTip.SetTip(_overrideEye, tip);
            AutomationProperties.SetName(_overrideEye, tip);
        }

        internal void FocusName() => _nameHost.Focus(NavigationMethod.Tab);
        internal void Locate(ParameterSource source) => _driver.Locate(source);

        internal void BeginRename() {
            if (!_name.IsVisible) return;
            var input = new TextBox { Text = _variable.Name, Padding = new Thickness(6, 2), MinWidth = 140, FontSize = 13 };
            void Finish(bool commit) {
                if (_name.IsVisible) return;
                _name.IsVisible = true;
                _nameHost.Children.Remove(input);
                if (commit && input.Text?.Trim() is { Length: > 0 } text)
                    _variable.Name = text;
            }
            input.LostFocus += (_, _) => Finish(true);
            input.AddHandler(InputElement.KeyDownEvent, (_, e) => {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                e.Handled = true;
                Finish(e.Key == Key.Enter);
                FocusName();
            }, RoutingStrategies.Bubble);
            _name.IsVisible = false;
            _nameHost.Children.Add(input);
            input.Focus();
            input.SelectAll();
        }

        Control CreateEditor() {
            switch (_variable.Kind) {
                case DriverValueKind.Vector2:
                    var pair = new VectorField(_variable.Clamp ? _variable.Min : double.NegativeInfinity,
                        _variable.Clamp ? _variable.Max : double.PositiveInfinity, .1, _variable.DisplayScale);
                    pair.Edited += v => _variable.Value = DriverValue.FromVector(v);
                    return pair;
                case DriverValueKind.Bool:
                    var toggle = new ToggleSwitch { MinWidth = 0, OnContent = "开", OffContent = "关" };
                    toggle.IsCheckedChanged += (_, _) => {
                        if (!_updating) _variable.Value = DriverValue.FromBool(toggle.IsChecked == true);
                    };
                    return toggle;
                case DriverValueKind.Color:
                    var colorPicker = _colorPicker = new ColorPicker { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
                    var colorHex = _colorHex = new TextBox { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
                    colorHex.Classes.Add("hex");
                    colorPicker.ColorChanged += (_, e) => {
                        if (_updating) return;
                        _updating = true;
                        try {
                            colorHex.Text = DriverValue.FormatColor(e.NewColor);
                            _variable.Value = DriverValue.FromColor(e.NewColor);
                        } finally {
                            _updating = false;
                        }
                    };
                    void CommitColor() {
                        if (_updating) return;
                        if (Color.TryParse(colorHex.Text, out var color)) {
                            _updating = true;
                            try {
                                colorPicker.Color = color;
                                _variable.Value = DriverValue.FromColor(color);
                            } finally {
                                _updating = false;
                            }
                        } else {
                            colorHex.Text = DriverValue.FormatColor(_variable.Value.AsColor());
                        }
                    }
                    colorHex.LostFocus += (_, _) => CommitColor();
                    colorHex.KeyDown += (_, e) => {
                        if (e.Key == Key.Enter) CommitColor();
                    };
                    var colorRow = new Grid { ColumnDefinitions = new ColumnDefinitions("52,*"), ColumnSpacing = 4 };
                    Grid.SetColumn(colorHex, 1);
                    colorRow.Children.Add(colorPicker);
                    colorRow.Children.Add(colorHex);
                    return colorRow;
                case DriverValueKind.Resource:
                    if (_variable.Value.Constraint is { Member: { } member } collectionType) {
                        var collections = new CollectionPicker(_window._surface.Services, member);
                        collections.ValueChanged += value => _variable.Value = DriverValue.FromResource(collectionType, value);
                        return collections;
                    }
                    if (_variable.Value.Constraint is not { } type || _window._surface.Registry.ResourceSlot(type) is not { } slot)
                        return new TextBlock { Text = "资源约束不可用" };
                    var picker = new FilePicker();
                    picker.Bind(_window._surface.Services, slot, default);
                    picker.ValueChanged += file => {
                        if (!_updating) _variable.Value = DriverValue.FromResource(type, file);
                    };
                    return picker;
                case DriverValueKind.String:
                    var text = new TextBox { MinWidth = 0, PlaceholderText = "文本值" };
                    text.TextChanging += (_, _) => {
                        if (!_updating) _variable.Value = DriverValue.FromString(text.Text);
                    };
                    return text;
                default:
                    bool clamped = _variable.Clamp && double.IsFinite(_variable.Min) && double.IsFinite(_variable.Max) && _variable.Max > _variable.Min;
                    var number = new ScrubNumber {
                        Minimum = clamped ? _variable.Min * _variable.DisplayScale : double.NegativeInfinity,
                        Maximum = clamped ? _variable.Max * _variable.DisplayScale : double.PositiveInfinity,
                        SmallChange = 0.1,
                        LargeChange = 1,
                        DragStep = 0.1,
                        Format = "0.###",
                        ShowFill = clamped && (_variable.Max - _variable.Min) * _variable.DisplayScale <= 1000,
                        MinWidth = 0,
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    number.ValueChanged += (_, e) => {
                        if (!_updating)
                            _variable.Value = DriverValue.FromNumber(e.NewValue / _variable.DisplayScale);
                    };
                    return number;
            }
        }

        void UpdateEditor() {
            _updating = true;
            try {
                var value = _variable.Value;
                switch (_editor) {
                    case CollectionPicker collections: collections.SetValue(value.AsResource() as ResourceCollection); break;
                    case FilePicker picker: picker.Value = value.AsResource(); break;
                    case VectorField pair: pair.Value = value.AsVector(); break;
                    case ScrubNumber number:
                        number.Value = value.AsNumber() * _variable.DisplayScale;
                        break;
                    case ToggleSwitch toggle: toggle.IsChecked = value.AsBool(); break;
                    case TextBox text when text.Text != value.AsString(): text.Text = value.AsString(); break;
                    default:
                        if (_colorPicker != null) {
                            var c = value.AsColor();
                            _colorPicker.Color = c;
                            if (_colorHex != null)
                                _colorHex.Text = DriverValue.FormatColor(c);
                        }
                        break;
                }
            } finally {
                _updating = false;
            }
        }

        void OnPropertyChanged(object? sender, PropertyChangedEventArgs e) {
            switch (e.PropertyName) {
                case nameof(SceneVariable.Value): UpdateEditor(); break;
                case nameof(SceneVariable.Unit):
                case nameof(SceneVariable.Min):
                case nameof(SceneVariable.Max):
                case nameof(SceneVariable.Clamp):
                    _slots[0] = _variable.CreateSlot();
                    MountEditor();
                    UpdateOverrideBar();
                    _previous = null;
                    Sample();
                    break;
                case nameof(SceneVariable.Name):
                    _slots[0] = _variable.CreateSlot();
                    UpdateName();
                    _window.LayoutRows();
                    break;
                case nameof(SceneVariable.IsExposed):
                    UpdateExposeState();
                    UpdateName();
                    UpdateOverrideBar();
                    _previous = null;
                    Sample();
                    break;
                case nameof(SceneVariable.Kind):
                    UpdateOverrideBar();
                    break;
            }
        }

        internal void SetReferences(int count, bool unknown) {
            if (_count == count && _unknown == unknown) return;
            _count = count;
            _unknown = unknown;
            _references.IsVisible = _references.IsEnabled = count > 0 || unknown;
            _references.Content = unknown ? $"{count} 处 +" : $"{count} 处";
            ToolTip.SetTip(_references, unknown ? "存在缺失来源，引用统计可能不完整" : "查看引用位置");
        }

        internal void UpdateWatch() {
            bool visible = Root.IsVisible && _variable.Drivers.Get(SceneVariable.ValueTarget).Exists(static d => d.IsEnabled);
            _liveCard.IsVisible = visible;
            _window._watchDirty |= visible
                ? _window._visibleSignals.Add(_variable.Id)
                : _window._visibleSignals.Remove(_variable.Id);
            if (!visible) _spark?.Clear();
        }

        internal void Sample() {
            if (!_liveCard.IsVisible || !_window._surface.TryGetVariableValue(_variable.Id, out var value)) return;
            _spark?.Push(value);
            if (_colorLiveSwatch != null && value.Kind == DriverValueKind.Color)
                DriverSlotButton.SetSwatchColor(_colorLiveSwatch, value.AsColor());
            if (_previous == value) return;
            _previous = value;
            var display = value.Kind switch {
                DriverValueKind.Number => (value.AsNumber() * _variable.DisplayScale).ToString("0.##"),
                DriverValueKind.Vector2 => value.FormatVector(_variable.DisplayScale),
                DriverValueKind.Bool => value.AsBool() ? "开" : "关",
                _ => value.AsString()
            };
            _output.Text = $"{display}{_variable.Unit}";
        }

        public void Dispose() {
            _variable.PropertyChanged -= OnPropertyChanged;
            _variable.Drivers.Changed -= UpdateWatch;
            _driver.Dispose();
        }
    }
}
