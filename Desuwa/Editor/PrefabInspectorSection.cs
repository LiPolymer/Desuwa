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

/// <summary>
/// Inspector section shown when a single <see cref="PrefabElement"/> is selected:
/// displays prefab metadata, quick actions (edit / unpack / promote), and editable
/// overrides for the prefab's public parameters.
/// </summary>
internal sealed class PrefabInspectorSection : StackPanel, IDisposable {
    readonly PrefabElement _element;
    readonly EditorWorkspace _workspace;
    readonly SceneSurface _surface;
    readonly IPrefabResolver? _resolver;
    readonly PrefabActions? _actions;
    readonly Window _owner;
    readonly List<Action> _cleanup = [];
    readonly DispatcherTimer _feedbackTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    event Action? _overridesChanged;
    InspectorSection? _ownedContext;
    Action? _syncSummary;
    Guid? _promotedPrefabId;
    bool _promoting;
    bool _disposed;

    internal PrefabInspectorSection(
        PrefabElement element,
        EditorWorkspace workspace,
        SceneSurface surface,
        IPrefabResolver? resolver,
        PrefabActions? actions,
        Window owner) {
        _element = element;
        _workspace = workspace;
        _surface = surface;
        _resolver = resolver;
        _actions = actions;
        _owner = owner;
        Spacing = 10;

        _feedbackTimer.Tick += OnFeedbackTimerTick;
        _element.PropertyChanged += OnElementChanged;
        _element.Drivers.Changed += SyncSummary;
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

    void OnElementChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (_disposed)
            return;
        if (e.PropertyName == nameof(PrefabElement.PrefabId)) {
            _feedbackTimer.Stop();
            _promotedPrefabId = null;
            _promoting = false;
            Rebuild();
        } else if (e.PropertyName == nameof(PrefabElement.Overrides)) {
            _overridesChanged?.Invoke();
            SyncSummary();
        }
    }

    void OnPrefabChanged(Guid id) {
        if (_disposed || id != _element.PrefabId)
            return;
        if (!Dispatcher.UIThread.CheckAccess()) {
            Dispatcher.UIThread.Post(() => {
                if (!_disposed && id == _element.PrefabId)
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
        _overridesChanged = null;
        _syncSummary = null;
        Children.Clear();
    }

    void Rebuild() {
        ClearBody();
        var info = _resolver?.Describe(_element.PrefabId);
        var doc = _resolver?.Resolve(_element.PrefabId) as ElementPrefabDocument;

        // Info card
        var sourceLabel = info?.Source switch {
            PrefabSource.SceneBundle => "当前壁纸素材集",
            PrefabSource.GlobalLibrary => "我的预置库",
            PrefabSource.Plugin => $"插件预置 · 只读 · {info.PluginKey}",
            _ => "未找到预置"
        };
        var titleText = info?.Name ?? "缺失预置";

        var infoHeader = new StackPanel {
            Spacing = 2,
            Children = {
                new TextBlock { Text = titleText, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = sourceLabel, FontSize = 11, Opacity = 0.72 }
            }
        };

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

        if (_actions != null) {
            if (info?.Source == PrefabSource.Plugin)
                actionRow.Children.Add(MakeAction("另存并切换…", FluentGlyph.Save, doc != null,
                    () => _ = _actions.CopyAndSwitchAsync(_element, _owner)));
            else
                actionRow.Children.Add(MakeAction("编辑预置", FluentGlyph.Edit, _actions.CanEditPrefab([_element]),
                    () => _actions.EditPrefab(_element)));
            actionRow.Children.Add(MakeAction("解包", FluentGlyph.BoxArrowUp, _actions.CanUnpack([_element]),
                () => _ = _actions.UnpackAsync(_element, _owner)));
            if (info?.Source == PrefabSource.SceneBundle) {
                var targetId = _element.PrefabId;
                actionRow.Children.Add(MakeAction(_promoting ? "保存中…" : "保存到我的预置库", FluentGlyph.Save, !_promoting,
                    () => _ = PromoteAsync(targetId)));
            }
        }

        var cardBody = new StackPanel { Children = { infoHeader, actionRow } };
        if (_promotedPrefabId == _element.PrefabId && info?.Source == PrefabSource.SceneBundle) {
            var feedback = new TextBlock {
                Text = "已保存副本到「我的预置库」，当前实例仍引用当前壁纸素材集。",
                FontSize = 11.5,
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            feedback.Bind(TextBlock.ForegroundProperty, feedback.GetResourceObservable("SystemFillColorSuccessBrush"));
            cardBody.Children.Add(feedback);
        }

        var card = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1),
            Child = cardBody
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
        Children.Add(card);

        if (doc == null)
            return;

        var exposed = doc.ResolveParameters(_surface.Registry);
        if (exposed.Any(p => p.Source.IsOwned))
            _ownedContext = new InspectorSection(_workspace, [_element], null, [], null, this) { ParameterDocument = doc.Content };
        AddSummary(exposed);
        if (exposed.Count == 0) {
            var hint = new TextBlock {
                Text = "此预置没有可用的公开参数。点击「编辑预置」可管理公开参数。",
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
                Children.Add(BuildParameterCard(parameter));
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
            _element.Overrides.TryGetValue(parameter.Id, out var value) && parameter.Accepts(value);
        reset.Click += (_, _) => {
            var next = _element.Overrides;
            foreach (var parameter in exposed)
                if (Matches(parameter))
                    next = next.Remove(parameter.Id);
            _workspace.Checkpoint();
            _element.Overrides = next;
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
            var stale = _element.Drivers.Where(pair => !validSlots.Contains(pair.Key)).Select(pair => pair.Value).ToArray();
            var keep = exposed.Where(Matches).Select(v => v.Id).ToHashSet();
            _workspace.Checkpoint();
            using (_element.Drivers.Batch()) {
                foreach (var stack in stale)
                    stack.Operations = [];
                _element.Overrides = _element.Overrides.RemoveRange(_element.Overrides.Keys.Where(id => !keep.Contains(id)));
            }
            _workspace.Checkpoint();
        };
        (int Values, int Stacks, int StaleValues, int StaleStacks)? last = null;
        _syncSummary = () => {
            int overridden = exposed.Count(Matches);
            int driven = 0;
            foreach (var slot in validSlots)
                if (_element.Drivers.Get(slot).Count > 0) driven++;
            int staleValues = _element.Overrides.Count - overridden;
            int staleStacks = _element.Drivers.Count - driven;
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

    Border BuildParameterCard(ExposedParameter parameter) {
        var variable = parameter.Descriptor;
        var displayName = parameter.Name;
        bool isOverridden = _element.Overrides.TryGetValue(parameter.Id, out var ov) && parameter.Accepts(ov);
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
        if (!parameter.Source.IsOwned) {
            var binding = parameter.CreateOverrideBinding(
                read: () => (_element.Overrides.TryGetValue(parameter.Id, out var latest), latest),
                write: value => _element.SetOverride(parameter.Id, value),
                clear: () => _element.RemoveOverride(parameter.Id),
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
        } else {
            void CommitOwned(ParameterValue value) {
                if (value == parameter.DefaultValue)
                    _element.RemoveOverride(parameter.Id);
                else
                    _element.SetOverride(parameter.Id, value);
            }
            var (ownedEditor, syncOwned) = parameter.CreateEditor(current, CommitOwned, _surface.Services, context: _ownedContext);
            editor = ownedEditor;
            void SyncOwned() {
                bool overridden = _element.Overrides.TryGetValue(parameter.Id, out var latest) && parameter.Accepts(latest);
                SyncResetButton(resetButton, overridden);
                syncOwned(overridden ? latest : parameter.DefaultValue);
            }
            _overridesChanged += SyncOwned;
            _cleanup.Add(() => _overridesChanged -= SyncOwned);
            resetButton.Click += (_, _) => {
                _workspace.Checkpoint();
                _element.RemoveOverride(parameter.Id);
                _workspace.Checkpoint();
            };
        }

        if (parameter.Drivable) {
            var slot = PrefabParameters.CreateParameterSlot(variable);
            var driverButton = new DriverSlotButton(_element, [slot], _surface, _workspace, isInline: true);
            driverButton.AttachField(editor);
            _cleanup.Add(driverButton.Dispose);
            trailing.Children.Add(driverButton);
        }

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, MinHeight = 22 };
        Grid.SetColumn(trailing, 1);
        headerRow.Children.Add(label);
        headerRow.Children.Add(trailing);

        var card = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 6, Children = { headerRow, editor } }
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
        return card;
    }

    static void SyncResetButton(Button button, bool isOverridden) {
        button.Opacity = isOverridden ? 1 : 0;
        button.IsHitTestVisible = isOverridden;
        button.IsEnabled = isOverridden;
        button.Focusable = isOverridden;
    }

    async System.Threading.Tasks.Task PromoteAsync(Guid targetId) {
        if (_actions == null || _promoting || _disposed || _element.PrefabId != targetId)
            return;
        _promoting = true;
        Rebuild();
        try {
            if (await _actions.PromoteToGlobalAsync(_element, _owner) && !_disposed && _element.PrefabId == targetId) {
                _promotedPrefabId = targetId;
                _feedbackTimer.Stop();
                _feedbackTimer.Start();
            }
        } finally {
            if (_element.PrefabId == targetId) {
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
        _element.PropertyChanged -= OnElementChanged;
        _element.Drivers.Changed -= SyncSummary;
        if (_resolver != null)
            _resolver.PrefabChanged -= OnPrefabChanged;
        ClearBody();
    }
}
