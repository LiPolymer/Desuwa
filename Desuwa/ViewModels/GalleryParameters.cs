using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.ViewModels;

public sealed partial class ExposedParameterItemViewModel : ObservableObject {
    internal ExposedParameter Parameter { get; }
    public Guid Id => Parameter.Id;
    public string FullName => Parameter.Descriptor.Name;
    public string Group => Parameter.Group;
    public string DisplayName => Parameter.Name;
    public DriverValueKind? Kind => Parameter.Descriptor.SignalKind;
    public ParameterValue DefaultValue => Parameter.DefaultValue;
    public string Unit => Parameter.Descriptor.Unit;
    public double DisplayScale => Parameter.Descriptor.DisplayScale;
    public double Min => Parameter.Descriptor.Min;
    public double Max => Parameter.Descriptor.Max;
    public bool Clamp => Parameter.Descriptor.Clamp;
    public bool HasDrivers => Parameter.HasDrivers;

    [ObservableProperty] public partial ParameterValue EffectiveValue { get; set; }
    [ObservableProperty] public partial bool IsOverridden { get; set; }
    bool _suppressOverrideChanged;
    internal event Action? OverrideStateChanged;

    partial void OnEffectiveValueChanged(ParameterValue value) {
        if (!_suppressOverrideChanged) OverrideStateChanged?.Invoke();
    }

    partial void OnIsOverriddenChanged(bool value) {
        if (!_suppressOverrideChanged) OverrideStateChanged?.Invoke();
    }

    internal void ApplyOverrideState(ParameterValue effectiveValue, bool isOverridden) {
        _suppressOverrideChanged = true;
        bool changed = false;
        try {
            if (EffectiveValue != effectiveValue) {
                EffectiveValue = effectiveValue;
                changed = true;
            }
            if (IsOverridden != isOverridden) {
                IsOverridden = isOverridden;
                changed = true;
            }
        } finally {
            _suppressOverrideChanged = false;
        }
        if (changed)
            OverrideStateChanged?.Invoke();
    }

    internal ExposedParameterItemViewModel(ExposedParameter parameter, ParameterValue effectiveValue, bool isOverridden) {
        Parameter = parameter;
        EffectiveValue = effectiveValue;
        IsOverridden = isOverridden;
    }
}

public sealed partial class ExposedParameterGroupViewModel(string groupName, IReadOnlyList<ExposedParameterItemViewModel> items)
    : ObservableObject {
    public string GroupName { get; } = groupName;
    public bool HasGroupTitle => GroupName.Length > 0;
    public IReadOnlyList<ExposedParameterItemViewModel> Items { get; } = items;
    [ObservableProperty] public partial bool IsExpanded { get; set; } = true;
}

public sealed partial class ScenePresetItemViewModel {
    public ObservableCollection<ExposedParameterGroupViewModel> ParameterGroups { get; } = [];
    [ObservableProperty] public partial bool HasExposedParameters { get; internal set; }
    [ObservableProperty] public partial bool HasOverriddenParameters { get; internal set; }
    internal int ParameterScan { get; set; }
    internal event Action? ParametersChanged;

    internal void UpdateOverriddenFlag() {
        foreach (var group in ParameterGroups) {
            foreach (var item in group.Items) {
                if (item.IsOverridden) {
                    HasOverriddenParameters = true;
                    return;
                }
            }
        }
        HasOverriddenParameters = false;
    }

    internal void ApplyParameters(IReadOnlyList<ExposedParameterGroupViewModel> groups) {
        var expanded = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var existing in ParameterGroups)
            expanded[existing.GroupName] = existing.IsExpanded;

        ParameterGroups.Clear();
        foreach (var group in groups) {
            if (expanded.TryGetValue(group.GroupName, out var isExpanded))
                group.IsExpanded = isExpanded;
            ParameterGroups.Add(group);
        }
        HasExposedParameters = ParameterGroups.Count > 0;
        UpdateOverriddenFlag();
        ParametersChanged?.Invoke();
    }
}

public sealed partial class GalleryViewModel {
    DispatcherTimer? _coverInvalidateTimer;
    readonly HashSet<string> _pendingCoverInvalidations = new(StringComparer.Ordinal);
    string? _suppressGalleryOverrideSceneId;

    internal IServiceProvider? ParameterServices { get; private set; }

    void InitParameters(IServiceProvider services) {
        ParameterServices = services;
        _library.Overrides.Changed += OnLibraryOverridesChanged;
        _library.Overrides.WriteFailed += OnLibraryOverridesWriteFailed;
    }

    void DisposeParameters() {
        _library.Overrides.Changed -= OnLibraryOverridesChanged;
        _library.Overrides.WriteFailed -= OnLibraryOverridesWriteFailed;
        _library.Overrides.Flush();
        if (_coverInvalidateTimer != null) {
            _coverInvalidateTimer.Stop();
            _coverInvalidateTimer = null;
        }
        _pendingCoverInvalidations.Clear();
    }

    void OnLibraryOverridesWriteFailed(string sceneId, Exception ex) {
        Dispatcher.UIThread.Post(() => {
            IsNoticeError = true;
            Notice = $"保存参数失败：{ex.Message}";
        });
    }

    void OnLibraryOverridesChanged(string sceneId) {
        if (string.Equals(_suppressGalleryOverrideSceneId, sceneId, StringComparison.Ordinal))
            return;
        Dispatcher.UIThread.Post(() => {
            if (SelectedPreset is { } selected && string.Equals(selected.Id, sceneId, StringComparison.Ordinal))
                _ = LoadExposedParametersAsync(selected);
        });
    }

    internal async Task LoadExposedParametersAsync(ScenePresetItemViewModel item) {
        if (item.Removed)
            return;
        int scan = ++item.ParameterScan;
        IReadOnlyList<ExposedParameterGroupViewModel> groups;
        try {
            groups = await Task.Run(() => ReadExposedParameterGroups(item.Id));
        } catch {
            groups = [];
        }
        if (item.Removed || item.ParameterScan != scan)
            return;
        item.ApplyParameters(groups);
    }

    IReadOnlyList<ExposedParameterGroupViewModel> ReadExposedParameterGroups(string sceneId) {
        var registry = _library.Registry;
        SceneDocument scene;
        try {
            scene = new SceneSerializer(registry).Deserialize(_library.ReadSnapshot(sceneId));
        } catch (UnsupportedSceneVersionException e) when (e.Preview != null) {
            scene = e.Preview;
        }

        var parameters = ParameterCatalog.Resolve(scene, registry);
        if (parameters.Count == 0)
            return [];

        var overrides = _library.Overrides.Load(sceneId);
        var grouped = parameters.ToLookup(parameter => parameter.Group, parameter => {
            bool overridden = overrides.TryGetValue(parameter.Id, out var value) && parameter.Accepts(value);
            return new ExposedParameterItemViewModel(parameter, overridden ? value : parameter.DefaultValue, overridden);
        }, StringComparer.Ordinal);
        bool showUngroupedTitle = grouped.Count > 1;
        var result = new List<ExposedParameterGroupViewModel>(grouped.Count);
        foreach (var g in grouped) {
            var title = g.Key.Length == 0 ? (showUngroupedTitle ? "未分组" : string.Empty) : g.Key;
            result.Add(new ExposedParameterGroupViewModel(title, g.ToArray()));
        }
        return result;
    }

    internal IPropertyBinding CreateExposedParameterOverrideBinding(
        ScenePresetItemViewModel preset,
        ExposedParameterItemViewModel item) =>
        item.Parameter.CreateOverrideBinding(
            read: () => (item.IsOverridden, item.EffectiveValue),
            write: value => SetExposedParameterValue(preset, item, value),
            clear: () => ResetExposedParameter(preset, item),
            subscribe: handler => item.OverrideStateChanged += handler,
            unsubscribe: handler => item.OverrideStateChanged -= handler);

    internal void SetExposedParameterValue(ScenePresetItemViewModel preset, ExposedParameterItemViewModel item, ParameterValue value) {
        if (!item.Parameter.Accepts(value))
            return;

        if (item.Clamp && value.TryGetSignal(out var sig) && sig.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
            value = ParameterValue.FromSignal(sig.Clamp(item.Min, item.Max));

        if (value == item.DefaultValue) {
            ResetExposedParameter(preset, item);
            return;
        }

        var prevValue = item.EffectiveValue;
        var prevOverridden = item.IsOverridden;
        item.ApplyOverrideState(value, true);
        preset.UpdateOverriddenFlag();

        _suppressGalleryOverrideSceneId = preset.Id;
        try {
            _desktop.SetVariableOverride(preset.Id, item.Id, value);
            Notice = null;
            _previews.MarkCoverStale(preset.Id);
            ScheduleCoverInvalidation(preset.Id);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
            item.ApplyOverrideState(prevValue, prevOverridden);
            preset.UpdateOverriddenFlag();
            IsNoticeError = true;
            Notice = $"保存参数失败：{ex.Message}";
        } finally {
            _suppressGalleryOverrideSceneId = null;
        }
    }

    internal void ResetExposedParameter(ScenePresetItemViewModel preset, ExposedParameterItemViewModel item) {
        if (!item.IsOverridden && item.EffectiveValue == item.DefaultValue)
            return;

        var prevValue = item.EffectiveValue;
        var prevOverridden = item.IsOverridden;
        item.ApplyOverrideState(item.DefaultValue, false);
        preset.UpdateOverriddenFlag();

        _suppressGalleryOverrideSceneId = preset.Id;
        try {
            _desktop.RemoveVariableOverride(preset.Id, item.Id);
            Notice = null;
            _previews.MarkCoverStale(preset.Id);
            ScheduleCoverInvalidation(preset.Id);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
            item.ApplyOverrideState(prevValue, prevOverridden);
            preset.UpdateOverriddenFlag();
            IsNoticeError = true;
            Notice = $"重置参数失败：{ex.Message}";
        } finally {
            _suppressGalleryOverrideSceneId = null;
        }
    }

    [RelayCommand]
    void ResetAllParameters(ScenePresetItemViewModel? preset) {
        if (preset == null || !preset.HasOverriddenParameters)
            return;

        var snapshots = new List<(ExposedParameterItemViewModel Item, ParameterValue Value, bool Overridden)>();
        foreach (var group in preset.ParameterGroups) {
            foreach (var item in group.Items) {
                if (item.IsOverridden || item.EffectiveValue != item.DefaultValue) {
                    snapshots.Add((item, item.EffectiveValue, item.IsOverridden));
                    item.ApplyOverrideState(item.DefaultValue, false);
                }
            }
        }
        preset.UpdateOverriddenFlag();

        _suppressGalleryOverrideSceneId = preset.Id;
        try {
            _desktop.ClearVariableOverrides(preset.Id);
            Notice = null;
            _previews.MarkCoverStale(preset.Id);
            ScheduleCoverInvalidation(preset.Id);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
            foreach (var (item, value, overridden) in snapshots)
                item.ApplyOverrideState(value, overridden);
            preset.UpdateOverriddenFlag();
            IsNoticeError = true;
            Notice = $"重置全部参数失败：{ex.Message}";
        } finally {
            _suppressGalleryOverrideSceneId = null;
        }
    }

    void ScheduleCoverInvalidation(string sceneId) {
        _pendingCoverInvalidations.Add(sceneId);
        if (_coverInvalidateTimer == null) {
            _coverInvalidateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _coverInvalidateTimer.Tick += (_, _) => {
                _coverInvalidateTimer.Stop();
                var ids = _pendingCoverInvalidations.ToArray();
                _pendingCoverInvalidations.Clear();
                foreach (var id in ids)
                    _previews.Invalidate(id);
            };
        }
        _coverInvalidateTimer.Stop();
        _coverInvalidateTimer.Start();
    }
}
