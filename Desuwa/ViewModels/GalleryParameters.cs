using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Driving;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public sealed partial class ExposedParameterItemViewModel : ObservableObject {
    public Guid Id { get; }
    public string FullName { get; }
    public string Group { get; }
    public string DisplayName { get; }
    public DriverValueKind Kind { get; }
    public DriverValue DefaultValue { get; }
    public string Unit { get; }
    public double DisplayScale { get; }
    public double Min { get; }
    public double Max { get; }
    public bool Clamp { get; }
    public bool HasDrivers { get; }

    [ObservableProperty] public partial DriverValue EffectiveValue { get; set; }
    [ObservableProperty] public partial bool IsOverridden { get; set; }

    public ExposedParameterItemViewModel(
        Guid id,
        string fullName,
        string group,
        string displayName,
        DriverValueKind kind,
        DriverValue defaultValue,
        DriverValue effectiveValue,
        bool isOverridden,
        string unit,
        double displayScale,
        double min,
        double max,
        bool clamp,
        bool hasDrivers) {
        Id = id;
        FullName = fullName;
        Group = group;
        DisplayName = displayName;
        Kind = kind;
        DefaultValue = defaultValue;
        EffectiveValue = effectiveValue;
        IsOverridden = isOverridden;
        Unit = unit;
        DisplayScale = displayScale;
        Min = min;
        Max = max;
        Clamp = clamp;
        HasDrivers = hasDrivers;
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
    internal int ParameterScan { get; set; }
    internal event Action? ParametersChanged;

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
        ParametersChanged?.Invoke();
    }
}

public sealed partial class GalleryViewModel {
    DispatcherTimer? _coverInvalidateTimer;
    readonly HashSet<string> _pendingCoverInvalidations = new(StringComparer.Ordinal);
    string? _suppressGalleryOverrideSceneId;

    void InitParameters() => _library.Overrides.Changed += OnLibraryOverridesChanged;

    void DisposeParameters() {
        _library.Overrides.Changed -= OnLibraryOverridesChanged;
        if (_coverInvalidateTimer != null) {
            _coverInvalidateTimer.Stop();
            _coverInvalidateTimer = null;
        }
        _pendingCoverInvalidations.Clear();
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
        byte[] snapshot;
        try {
            snapshot = _library.ReadSnapshot(sceneId);
        } catch {
            return [];
        }

        if (JsonNode.Parse(snapshot) is not JsonObject root || root["variables"] is not JsonArray variables)
            return [];

        var overrides = _library.Overrides.Load(sceneId);
        var entries = new List<ExposedParameterItemViewModel>();
        foreach (var node in variables.OfType<JsonObject>()) {
            if (node["exposed"] is not JsonValue expVal || !expVal.TryGetValue<bool>(out var exposed) || !exposed)
                continue;
            if (node["id"] is not JsonValue idVal || !idVal.TryGetValue<string>(out var idText) ||
                !Guid.TryParse(idText, out var id) || id == Guid.Empty)
                continue;
            if (node["kind"] is not JsonValue kindVal || !kindVal.TryGetValue<string>(out var kindName))
                continue;
            if (!node.TryGetPropertyValue("value", out var valueNode))
                continue;

            DriverValueKind kind;
            DriverValue defaultValue;
            try {
                kind = DriverCodec.ParseValueKind(kindName);
                defaultValue = DriverCodec.DecodeValue(valueNode, kind);
            } catch (JsonException) {
                continue;
            }

            var fullName = node["name"] is JsonValue nameVal && nameVal.TryGetValue<string>(out var rawName)
                ? rawName
                : "变量";
            int split = fullName.LastIndexOf('/');
            string group = split > 0 && split < fullName.Length - 1 ? fullName[..split].Trim() : string.Empty;
            string displayName = group.Length == 0 ? fullName : fullName[(split + 1)..].Trim();

            var unit = node["unit"] is JsonValue unitVal && unitVal.TryGetValue<string>(out var u) ? u : string.Empty;
            var displayScale = ReadFiniteOrDefault(node, "displayScale", 1);
            if (!DriverMath.IsFiniteInRange(displayScale, 0.000001, 1_000_000))
                displayScale = 1;
            var min = ReadFiniteOrDefault(node, "min", -100);
            var max = ReadFiniteOrDefault(node, "max", 100);
            if (min > max)
                (min, max) = (max, min);
            var clamp = node["clamp"] is JsonValue clampVal && clampVal.TryGetValue<bool>(out var c) && c;
            bool hasDrivers = HasEnabledVariableDrivers(node["drivers"]);

            bool isOverridden = overrides.TryGetValue(id, out var ov) && ov.Kind == kind;
            var effective = isOverridden ? ov : defaultValue;

            entries.Add(new ExposedParameterItemViewModel(
                id, fullName, group, displayName, kind, defaultValue, effective, isOverridden,
                unit, displayScale, min, max, clamp, hasDrivers));
        }

        if (entries.Count == 0)
            return [];

        var grouped = entries.ToLookup(e => e.Group, StringComparer.Ordinal);
        bool showUngroupedTitle = grouped.Count > 1;
        var result = new List<ExposedParameterGroupViewModel>(grouped.Count);
        foreach (var g in grouped) {
            var title = g.Key.Length == 0 ? (showUngroupedTitle ? "未分组" : string.Empty) : g.Key;
            result.Add(new ExposedParameterGroupViewModel(title, g.ToArray()));
        }
        return result;
    }

    static double ReadFiniteOrDefault(JsonObject obj, string key, double fallback) {
        if (obj[key] is JsonValue val && val.TryGetValue<double>(out var number) && double.IsFinite(number))
            return number;
        return fallback;
    }

    static bool HasEnabledVariableDrivers(JsonNode? driversNode) {
        if (driversNode is not JsonObject driversObj)
            return false;
        if (driversObj[SceneVariable.ValueTarget] is not JsonArray list)
            return false;
        foreach (var item in list.OfType<JsonObject>()) {
            if (item["enabled"] is JsonValue en && en.TryGetValue<bool>(out var enabled) && !enabled)
                continue;
            return true;
        }
        return false;
    }

    internal void SetExposedParameterValue(ScenePresetItemViewModel preset, ExposedParameterItemViewModel item, DriverValue value) {
        if (value.Kind != item.Kind)
            return;

        if (item.Clamp && value.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
            value = value.Clamp(item.Min, item.Max);

        if (value == item.DefaultValue) {
            ResetExposedParameter(preset, item);
            return;
        }

        item.EffectiveValue = value;
        item.IsOverridden = true;

        _suppressGalleryOverrideSceneId = preset.Id;
        try {
            _desktop.SetVariableOverride(preset.Id, item.Id, value);
        } finally {
            _suppressGalleryOverrideSceneId = null;
        }
        ScheduleCoverInvalidation(preset.Id);
    }

    internal void ResetExposedParameter(ScenePresetItemViewModel preset, ExposedParameterItemViewModel item) {
        if (!item.IsOverridden && item.EffectiveValue == item.DefaultValue)
            return;

        item.EffectiveValue = item.DefaultValue;
        item.IsOverridden = false;

        _suppressGalleryOverrideSceneId = preset.Id;
        try {
            _desktop.RemoveVariableOverride(preset.Id, item.Id);
        } finally {
            _suppressGalleryOverrideSceneId = null;
        }
        ScheduleCoverInvalidation(preset.Id);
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
