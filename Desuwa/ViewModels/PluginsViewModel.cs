using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Plugins;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public sealed partial class PluginItemViewModel : ViewModelBase {
    readonly Action<PluginItemViewModel, bool> _onToggle;
    bool _suppressToggle;

    public string Id { get; }
    public string Name { get; }
    public string Version { get; }
    public string? Author { get; }
    public string? Description { get; }
    public bool IsBuiltIn { get; }
    public bool CanToggle => !IsBuiltIn;
    public PluginLoadStatus Status { get; }
    public string StatusLabel { get; }
    public string? Error { get; }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public string Summary { get; }
    public string MetaLine { get; }
    public bool IsHealthy => Status == PluginLoadStatus.Loaded;
    public bool IsWarning => Status is PluginLoadStatus.Disabled or PluginLoadStatus.Incompatible;
    public bool IsFailed => Status == PluginLoadStatus.Failed;

    [ObservableProperty] public partial bool IsEnabled { get; set; }

    internal PluginItemViewModel(
        PluginLoadResult result,
        bool isEnabled,
        string summary,
        Action<PluginItemViewModel, bool> onToggle) {
        _onToggle = onToggle;
        Id = result.PluginId;
        Name = result.Manifest?.Name ?? result.PluginId;
        Version = result.Manifest?.Version ?? PluginApiVersion.Current.ToString();
        Author = result.Manifest?.Author;
        Description = result.Manifest?.Description;
        IsBuiltIn = result.IsBuiltIn;
        Status = result.Status;
        Error = result.Error;
        Summary = summary;
        StatusLabel = result.Status switch {
            PluginLoadStatus.Loaded => "已加载",
            PluginLoadStatus.Disabled => "已禁用",
            PluginLoadStatus.Incompatible => "API 不兼容",
            _ => "加载失败"
        };

        var parts = new List<string> { $"v{Version}", Id };
        if (!string.IsNullOrWhiteSpace(Author))
            parts.Add(Author);
        MetaLine = string.Join(" · ", parts);

        _suppressToggle = true;
        IsEnabled = isEnabled;
        _suppressToggle = false;
    }

    partial void OnIsEnabledChanged(bool value) {
        if (!_suppressToggle && CanToggle)
            _onToggle(this, value);
    }
}

public sealed partial class PluginsViewModel : ViewModelBase {
    readonly AppSettings _settings;
    readonly Action _restart;
    readonly HashSet<string> _initialDisabled;

    public ObservableCollection<PluginItemViewModel> ExternalPlugins { get; } = [];
    public ObservableCollection<PluginItemViewModel> BuiltInPlugins { get; } = [];

    public bool HasExternalPlugins => ExternalPlugins.Count > 0;
    public bool ShowEmptyExternal => ExternalPlugins.Count == 0;
    public string PluginsDirectory => AppSettings.PluginsDirectory;
    public string ApiVersionText => $"框架 API v{PluginApiVersion.Current}";
    public string OverviewText { get; }

    [ObservableProperty] public partial bool RestartRequired { get; set; }

    internal PluginsViewModel(PluginLoader loader, AppSettings settings, Action restart) {
        _settings = settings;
        _restart = restart;
        _initialDisabled = new HashSet<string>(settings.DisabledPlugins, StringComparer.Ordinal);

        int loaded = 0, disabled = 0, issues = 0;
        foreach (var result in loader.Results) {
            if (result.Status == PluginLoadStatus.Loaded) loaded++;
            else if (result.Status == PluginLoadStatus.Disabled) disabled++;
            else issues++;

            var summary = BuildContributionSummary(loader.Registry, result.PluginId);
            bool enabled = result.IsBuiltIn || !settings.DisabledPlugins.Contains(result.PluginId);
            var item = new PluginItemViewModel(result, enabled, summary, OnPluginToggled);
            if (result.IsBuiltIn)
                BuiltInPlugins.Add(item);
            else
                ExternalPlugins.Add(item);
        }

        OverviewText = issues > 0
            ? $"已加载 {loaded} 个 · 已禁用 {disabled} 个 · 异常 {issues} 个"
            : disabled > 0
                ? $"已加载 {loaded} 个 · 已禁用 {disabled} 个"
                : $"已加载 {loaded} 个插件";
    }

    void OnPluginToggled(PluginItemViewModel item, bool enabled) {
        if (enabled)
            _settings.DisabledPlugins.Remove(item.Id);
        else
            _settings.DisabledPlugins.Add(item.Id);
        _settings.Save();
        RestartRequired = !_settings.DisabledPlugins.SetEquals(_initialDisabled);
    }

    [RelayCommand]
    void OpenPluginsDirectory() {
        try {
            Directory.CreateDirectory(PluginsDirectory);
            Process.Start(new ProcessStartInfo {
                FileName = PluginsDirectory,
                UseShellExecute = true
            });
        } catch (Exception) {
            // Best effort.
        }
    }

    [RelayCommand]
    void RestartApp() => _restart();

    static string BuildContributionSummary(PluginRegistry registry, string pluginId) {
        string prefix = pluginId + ":";
        int elements = 0, modifiers = 0, drivers = 0, arrangements = 0;
        foreach (var reg in registry.Registrations) {
            if (!reg.Id.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            switch (reg) {
                case ElementRegistration: elements++; break;
                case ModifierRegistration: modifiers++; break;
                case DriverRegistration: drivers++; break;
                case ArrangementRegistration: arrangements++; break;
            }
        }
        int pages = registry.Pages.Count(p => string.Equals(p.PluginId, pluginId, StringComparison.Ordinal));

        var parts = new List<string>();
        if (elements > 0) parts.Add($"{elements} 个组件");
        if (modifiers > 0) parts.Add($"{modifiers} 个修饰器");
        if (drivers > 0) parts.Add($"{drivers} 个驱动");
        if (arrangements > 0) parts.Add($"{arrangements} 个布局");
        if (pages > 0) parts.Add($"{pages} 个页面");
        return parts.Count > 0 ? string.Join(" · ", parts) : "无注册内容";
    }
}
