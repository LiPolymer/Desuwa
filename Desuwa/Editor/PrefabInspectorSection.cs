using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed class PrefabInspectorSection : StackPanel, IDisposable {
    readonly IPrefabInstance _instance;
    readonly ModifierStack? _stack;
    readonly EditorWorkspace _workspace;
    readonly SceneSurface _surface;
    readonly IPrefabResolver? _resolver;
    readonly PrefabActions? _actions;
    readonly Window _owner;
    readonly List<Action> _cleanup = [];
    readonly List<DriverSlotButton> _driverButtons = [];
    readonly DispatcherTimer _feedbackTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    event Action? _overridesChanged;
    InspectorSection? _ownedContext;
    Action? _syncSummary;
    Guid? _promotedPrefabId;
    bool _promoting;
    bool _disposed;

    internal PrefabInspectorSection(
        IPrefabInstance instance,
        EditorWorkspace workspace,
        SceneSurface surface,
        IPrefabResolver? resolver,
        PrefabActions? actions,
        Window owner,
        ModifierStack? stack = null) {
        _instance = instance;
        _stack = stack;
        _workspace = workspace;
        _surface = surface;
        _resolver = resolver;
        _actions = actions;
        _owner = owner;
        Spacing = 10;

        _feedbackTimer.Tick += OnFeedbackTimerTick;
        ((System.ComponentModel.INotifyPropertyChanged)_instance).PropertyChanged += OnInstanceChanged;
        _instance.Drivers.Changed += SyncSummary;
        if (_resolver != null)
            _resolver.PrefabChanged += OnPrefabChanged;

        Rebuild();
    }

    void OnFeedbackTimerTick(object? sender, EventArgs e) {
        _feedbackTimer.Stop();
        if (_disposed || _promotedPrefabId == null)
            return;
        _promotedPrefabId = null;
        Rebuild();
    }

    void OnInstanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (_disposed)
            return;
        if (e.PropertyName == nameof(IPrefabInstance.PrefabId)) {
            _feedbackTimer.Stop();
            _promotedPrefabId = null;
            _promoting = false;
            Rebuild();
        } else if (e.PropertyName == nameof(IPrefabInstance.Overrides)) {
            _overridesChanged?.Invoke();
            SyncSummary();
        }
    }

    void OnPrefabChanged(Guid id) {
        if (_disposed || id != _instance.PrefabId)
            return;
        if (!Dispatcher.UIThread.CheckAccess()) {
            Dispatcher.UIThread.Post(() => {
                if (!_disposed && id == _instance.PrefabId)
                    Rebuild();
            });
            return;
        }
        Rebuild();
    }

    void ClearBody() {
        _ownedContext?.Dispose();
        _ownedContext = null;
        foreach (var c in _cleanup)
            c();
        _cleanup.Clear();
        foreach (var button in _driverButtons)
            button.Dispose();
        _driverButtons.Clear();
        _overridesChanged = null;
        _syncSummary = null;
        Children.Clear();
    }

    void Rebuild() {
        ClearBody();
        var info = _resolver?.Describe(_instance.PrefabId);
        var doc = _resolver?.Resolve(_instance.PrefabId);
        var expectedKind = _instance is PrefabModifier ? PrefabKind.Modifier : PrefabKind.Element;
        if (doc?.Kind != expectedKind)
            doc = null;

        // Plugin-registered prefabs present as native components; unpack/copy remain in context and overflow menus.
        if (!(info?.Source == PrefabSource.Plugin && doc != null)) {
            var sourceLabel = info?.Source switch {
                PrefabSource.SceneBundle => "当前壁纸素材集",
                PrefabSource.GlobalLibrary => "我的预置库",
                PrefabSource.Plugin => $"插件预置 · 只读 · {info.PluginKey}",
                _ => "未找到预置"
            };
            var titleText = doc?.Name ?? $"缺失预置 · {info?.Name ?? _instance.PrefabId.ToString("D")}";

            var infoHeader = new StackPanel { Spacing = 2 };
            if (_stack == null || doc == null)
                infoHeader.Children.Add(new TextBlock {
                    Text = titleText, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
                });
            var source = new TextBlock {
                Text = sourceLabel, FontSize = 11, Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(source, info?.Description ?? sourceLabel);
            infoHeader.Children.Add(source);

            var actionRow = new WrapPanel { Orientation = Orientation.Horizontal };
            Button MakeAction(string text, FluentGlyph icon, bool enabled, Action click) {
                var btn = new Button {
                    Padding = new Thickness(8, 4),
                    Margin = new Thickness(0, 6, 6, 0),
                    IsEnabled = enabled,
                    Content = new StackPanel {
                        Orientation = Orientation.Horizontal,
                        Spacing = 5,
                        Children = {
                            new FluentIcon { Icon = icon, FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                        }
                    }
                };
                btn.Click += (_, _) => click();
                return btn;
            }

            if (_instance is PrefabElement element && _actions != null) {
                if (info?.Source == PrefabSource.Plugin)
                    actionRow.Children.Add(MakeAction("另存并切换…", FluentGlyph.Save, false,
                        () => _ = _actions.CopyAndSwitchAsync(element, _owner)));
                else
                    actionRow.Children.Add(MakeAction("编辑预置", FluentGlyph.Edit, _actions.CanEditPrefab([element]),
                        () => _actions.EditPrefab(element)));
                actionRow.Children.Add(MakeAction("解包", FluentGlyph.BoxArrowUp, _actions.CanUnpack([element]),
                    () => _ = _actions.UnpackAsync(element, _owner)));
            } else if (_instance is PrefabModifier modifier && _stack != null && doc != null) {
                if (info is { IsReadOnly: false }) {
                    actionRow.Children.Add(MakeAction("编辑预置", FluentGlyph.Edit, true,
                        () => _ = _stack.EditPrefabAsync(modifier)));
                }
                actionRow.Children.Add(MakeAction("解包", FluentGlyph.BoxArrowUp, true,
                    () => _ = _stack.UnpackAsync(modifier)));
            }
            if (_actions != null && info?.Source == PrefabSource.SceneBundle && doc != null) {
                var targetId = _instance.PrefabId;
                actionRow.Children.Add(MakeAction(_promoting ? "保存中…" : "保存到我的预置库", FluentGlyph.Save, !_promoting,
                    () => _ = PromoteAsync(targetId)));
            }

            var cardBody = new StackPanel { Children = { infoHeader, actionRow } };
            if (_promotedPrefabId == _instance.PrefabId && info?.Source == PrefabSource.SceneBundle) {
                var feedback = new TextBlock {
                    Text = "已保存副本到「我的预置库」，当前实例仍引用当前壁纸素材集。",
                    FontSize = 11.5,
                    Margin = new Thickness(0, 6, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                feedback.Bind(TextBlock.ForegroundProperty, feedback.GetResourceObservable("SystemFillColorSuccessBrush"));
                cardBody.Children.Add(feedback);
            }

            if (_stack != null) {
                Children.Add(cardBody);
            } else {
                var card = new Border {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8),
                    BorderThickness = new Thickness(1),
                    Child = cardBody
                };
                card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
                card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
                Children.Add(card);
            }
        }

        if (doc == null)
            return;

        var exposed = doc.ResolveParameters(_surface.Registry);
        if (exposed.Any(p => p.Source.IsOwned))
            _ownedContext = new InspectorSection(_workspace, _stack?.Selection ?? [(PrefabElement)_instance], null, [], null, this) {
                ParameterVariables = doc is ModifierPrefabDocument stack ? stack.Variables : ((ElementPrefabDocument)doc).Content.Variables
            };
        AddSummary(exposed);
        if (exposed.Count == 0) {
            var hint = new TextBlock {
                Text = info?.Source == PrefabSource.Plugin ? "此预置没有可用的公开参数。另存副本后可编辑。" : "此预置没有可用的公开参数。点击「编辑预置」可管理公开参数。",
                FontSize = 12,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap
            };
            Children.Add(hint);
            return;
        }

        var groups = exposed.ToLookup(parameter => parameter.Group, StringComparer.Ordinal);
        bool showUngroupedTitle = groups.Count > 1;

        foreach (var group in groups) {
            var title = group.Key.Length == 0 ? (showUngroupedTitle ? "未分组" : string.Empty) : group.Key;
            if (title.Length > 0) {
                var heading = new TextBlock {
                    Text = title,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                heading.Bind(TextBlock.ForegroundProperty, heading.GetResourceObservable("TextFillColorSecondaryBrush"));
                Children.Add(heading);
            }
            foreach (var parameter in group)
                Children.Add(BuildParameterRow(parameter));
        }
    }

    void SyncSummary() => _syncSummary?.Invoke();

    void AddSummary(IReadOnlyList<ExposedParameter> exposed) {
        var summary = new TextBlock {
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
        };
        var reset = new Button {
            Content = "全部重置", FontSize = 12, Padding = new Thickness(8, 3), MinHeight = 26
        };
        ToolTip.SetTip(reset, "恢复所有可用参数的默认值，保留驱动器和失效的覆盖");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(reset, 1);
        row.Children.Add(summary);
        row.Children.Add(reset);
        Children.Add(row);
        var warning = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        warning.Bind(TextBlock.ForegroundProperty, warning.GetResourceObservable("SystemFillColorCautionBrush"));
        Children.Add(warning);
        var clean = new Button { Content = "清理失效配置…", FontSize = 12, Padding = new Thickness(8, 3) };
        Children.Add(clean);

        var validSlots = exposed.Where(p => p.Drivable)
            .Select(p => PrefabParameters.SlotIdFor(p.Id)).ToHashSet(StringComparer.Ordinal);
        bool Matches(ExposedParameter parameter) =>
            _instance.Overrides.TryGetValue(parameter.Id, out var value) && parameter.Accepts(value);
        reset.Click += (_, _) => {
            var next = _instance.Overrides;
            foreach (var parameter in exposed)
                if (Matches(parameter))
                    next = next.Remove(parameter.Id);
            _workspace.Checkpoint();
            _instance.Overrides = next;
            _workspace.Checkpoint();
        };
        clean.Click += async (_, _) => {
            var dialog = new FAContentDialog {
                Title = "清理失效配置？",
                Content = "将移除此实例中参数已隐藏、已删除或类型不匹配的覆盖，以及参数不存在或不可驱动的驱动栈。不会更改预置本身。",
                PrimaryButtonText = "清理",
                CloseButtonText = "取消"
            };
            if (await dialog.ShowAsync(_owner) != FAContentDialogResult.Primary ||
                !Children.Contains(clean))
                return;
            var stale = _instance.Drivers.Where(pair => !validSlots.Contains(pair.Key)).Select(pair => pair.Value).ToArray();
            var keep = exposed.Where(Matches).Select(v => v.Id).ToHashSet();
            _workspace.Checkpoint();
            using (_instance.Drivers.Batch()) {
                foreach (var stack in stale)
                    stack.Operations = [];
                _instance.Overrides = _instance.Overrides.RemoveRange(_instance.Overrides.Keys.Where(id => !keep.Contains(id)));
            }
            _workspace.Checkpoint();
        };
        (int Values, int Stacks, int StaleValues, int StaleStacks)? last = null;
        _syncSummary = () => {
            int overridden = exposed.Count(Matches);
            int driven = 0;
            foreach (var slot in validSlots)
                if (_instance.Drivers.Get(slot).Count > 0) driven++;
            int staleValues = _instance.Overrides.Count - overridden;
            int staleStacks = _instance.Drivers.Count - driven;
            var counts = (overridden, driven, staleValues, staleStacks);
            if (last == counts) return;
            last = counts;
            row.IsVisible = exposed.Count > 0;
            reset.IsEnabled = overridden > 0;
            summary.Text = $"{exposed.Count} 个参数 · 已覆盖 {overridden} · 已绑定 {driven}";
            clean.IsVisible = warning.IsVisible = staleValues + staleStacks > 0;
            warning.Text = warning.IsVisible
                ? $"有 {staleValues} 个覆盖、{staleStacks} 个驱动栈未生效。已保留配置，请检查预置的公开参数和类型。"
                : null;
        };
        SyncSummary();
    }

    StackPanel BuildParameterRow(ExposedParameter parameter) {
        var variable = parameter.Descriptor;
        var displayName = parameter.Name;
        bool isOverridden = _instance.Overrides.TryGetValue(parameter.Id, out var ov) && parameter.Accepts(ov);
        var current = isOverridden ? ov : parameter.DefaultValue;

        var label = new TextBlock {
            Text = displayName,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(label, string.IsNullOrEmpty(variable.Unit) ? variable.Name : $"{variable.Name}（{variable.Unit}）");

        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (parameter.HasDrivers) {
            var fx = new Border {
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "fx", FontSize = 10, FontWeight = FontWeight.SemiBold, FontStyle = FontStyle.Italic }
            };
            fx.Bind(Border.BackgroundProperty, fx.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            ToolTip.SetTip(fx, "此参数受预置内部驱动器控制，修改的是其基础值");
            trailing.Children.Add(fx);
        }

        // Fixed 22x22 slot so showing/hiding reset never shifts card height.
        var resetButton = new Button {
            Content = new FluentIcon { Icon = FluentGlyph.ArrowReset, FontSize = 12 },
            Width = 22,
            Height = 22,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        SyncResetButton(resetButton, isOverridden);
        ToolTip.SetTip(resetButton, "恢复预置默认值");
        AutomationProperties.SetName(resetButton, $"恢复 {displayName} 为预置默认值");
        trailing.Children.Add(resetButton);

        Control editor;
        if (!parameter.Source.IsOwned && parameter.PropertyType != null) {
            var binding = parameter.CreateOverrideBinding(
                read: () => (_instance.Overrides.TryGetValue(parameter.Id, out var latest), latest),
                write: value => _instance.SetOverride(parameter.Id, value),
                clear: () => _instance.RemoveOverride(parameter.Id),
                subscribe: handler => _overridesChanged += handler,
                unsubscribe: handler => _overridesChanged -= handler,
                editSession: _workspace);
            _cleanup.Add(binding.Dispose);
            binding.Changed += () => SyncResetButton(resetButton, binding.IsOverridden);
            resetButton.Click += (_, _) => {
                _workspace.Checkpoint();
                binding.Reset();
                _workspace.Checkpoint();
            };
            var buildCtx = new EditorBuildContext(_surface.Services, parameter.Source.Field?.Slot, _ownedContext, _ownedContext?.Lifetime ?? default);
            editor = new FieldHost(EditorRegistry.Create(binding, buildCtx));
        } else if (!parameter.Source.IsOwned) {
            resetButton.Click += (_, _) => {
                _workspace.Checkpoint();
                _instance.RemoveOverride(parameter.Id);
                _workspace.Checkpoint();
            };
            void SyncUnavailable() {
                bool overridden = _instance.Overrides.TryGetValue(parameter.Id, out var latest) && parameter.Accepts(latest);
                SyncResetButton(resetButton, overridden);
            }
            _overridesChanged += SyncUnavailable;
            _cleanup.Add(() => _overridesChanged -= SyncUnavailable);
            var missing = new TextBlock {
                Text = "当前资源类型不可用（可能缺少对应插件）",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            };
            missing.Bind(TextBlock.ForegroundProperty, missing.GetResourceObservable("TextFillColorTertiaryBrush"));
            editor = missing;
        } else {
            void CommitOwned(ParameterValue value) {
                if (value == parameter.DefaultValue)
                    _instance.RemoveOverride(parameter.Id);
                else
                    _instance.SetOverride(parameter.Id, value);
            }
            var (ownedEditor, syncOwned) = parameter.CreateEditor(current, CommitOwned, _surface.Services, context: _ownedContext);
            editor = ownedEditor;
            void SyncOwned() {
                bool overridden = _instance.Overrides.TryGetValue(parameter.Id, out var latest) && parameter.Accepts(latest);
                SyncResetButton(resetButton, overridden);
                syncOwned(overridden ? latest : parameter.DefaultValue);
            }
            _overridesChanged += SyncOwned;
            _cleanup.Add(() => _overridesChanged -= SyncOwned);
            resetButton.Click += (_, _) => {
                _workspace.Checkpoint();
                _instance.RemoveOverride(parameter.Id);
                _workspace.Checkpoint();
            };
        }

        if (parameter.Drivable && parameter.PropertyType != null) {
            var slot = PrefabParameters.CreateParameterSlot(variable);
            var driverButton = new DriverSlotButton(_instance, [slot], _surface, _workspace, isInline: true);
            driverButton.AttachField(editor);
            _driverButtons.Add(driverButton);
            trailing.Children.Add(driverButton);
        }

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, MinHeight = 22 };
        Grid.SetColumn(trailing, 1);
        headerRow.Children.Add(label);
        headerRow.Children.Add(trailing);

        return new StackPanel {
            Spacing = 4,
            Children = { headerRow, editor }
        };
    }

    internal void Locate(ParameterSource source) {
        Dispatcher.UIThread.Post(() => {
            if (_disposed) return;
            foreach (var button in _driverButtons)
                if (button.Locate(source)) return;
            this.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    static void SyncResetButton(Button button, bool isOverridden) {
        button.Opacity = isOverridden ? 1 : 0;
        button.IsHitTestVisible = isOverridden;
        button.IsEnabled = isOverridden;
        button.Focusable = isOverridden;
    }

    async System.Threading.Tasks.Task PromoteAsync(Guid targetId) {
        if (_actions == null || _promoting || _disposed || _instance.PrefabId != targetId)
            return;
        _promoting = true;
        Rebuild();
        try {
            if (await _actions.PromoteToGlobalAsync(_instance, _owner) && !_disposed && _instance.PrefabId == targetId) {
                _promotedPrefabId = targetId;
                _feedbackTimer.Stop();
                _feedbackTimer.Start();
            }
        } finally {
            if (_instance.PrefabId == targetId) {
                _promoting = false;
                if (!_disposed)
                    Rebuild();
            }
        }
    }

    public void Dispose() {
        _disposed = true;
        _feedbackTimer.Stop();
        _feedbackTimer.Tick -= OnFeedbackTimerTick;
        ((System.ComponentModel.INotifyPropertyChanged)_instance).PropertyChanged -= OnInstanceChanged;
        _instance.Drivers.Changed -= SyncSummary;
        if (_resolver != null)
            _resolver.PrefabChanged -= OnPrefabChanged;
        ClearBody();
    }
}
