using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.ViewModels;

public sealed record PluginContributionItem(string Kind, string Name, string Id);

public sealed record PluginContributionGroup(string Kind, string Header, IReadOnlyList<PluginContributionItem> Items);

public sealed record PluginDependencyItem(string Id, string StatusLabel, bool IsLoaded, bool IsMissing);

public sealed partial class PluginItemViewModel : ViewModelBase {
    readonly Action<PluginItemViewModel, bool> _onToggle;
    readonly Action<PluginItemViewModel, bool> _onUninstallToggle;
    readonly Func<double, Control>? _builtInIconFactory;
    bool _suppressToggle;

    public string Id { get; }
    public string Name { get; }
    public string Version { get; }
    public string? Author { get; }
    public string? Description { get; }
    public string? Url { get; }
    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);
    public bool IsBuiltIn { get; }
    public bool IsDevOverride { get; }
    public bool CanToggle => !IsBuiltIn && !IsDevOverride;
    public bool CanUninstall => !IsBuiltIn && !IsDevOverride && !string.IsNullOrWhiteSpace(PluginDirectory);
    public string? PluginDirectory { get; }
    public bool HasPluginDirectory => !string.IsNullOrWhiteSpace(PluginDirectory) && Directory.Exists(PluginDirectory);
    public string DataDirectory { get; }
    public PluginLoadStatus Status { get; }
    public string StatusLabel { get; }
    public string? Error { get; }
    public string? ErrorDetails { get; }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorDetails);
    public string Summary { get; }
    public string MetaLine { get; }
    public string VersionTag => $"v{Version}";
    public string ListSubtitle => !string.IsNullOrWhiteSpace(Description) ? Description! : MetaLine;
    public string? ReadmeText { get; }
    public string EffectiveReadme { get; }
    public bool HasReadme => !string.IsNullOrWhiteSpace(EffectiveReadme);
    public Bitmap? IconBitmap { get; }
    public bool HasCustomIcon => IconBitmap != null;
    public Control ListIcon => CreateIconControl(18);
    public Control DetailIcon => CreateIconControl(26);
    public bool HasSettings { get; }
    public IReadOnlyList<PluginContributionItem> Contributions { get; }
    public IReadOnlyList<PluginContributionGroup> ContributionGroups { get; }
    public bool HasContributions => Contributions.Count > 0;
    public IReadOnlyList<PluginDependencyItem> Dependencies { get; }
    public bool HasDependencies => Dependencies.Count > 0;
    public bool IsHealthy => Status == PluginLoadStatus.Loaded && !IsPendingUninstall;
    public bool IsWarning => Status is PluginLoadStatus.Disabled or PluginLoadStatus.Incompatible || IsPendingUninstall;
    public bool IsFailed => Status == PluginLoadStatus.Failed;
    public string UninstallButtonText => IsPendingUninstall ? "撤销移除" : "移除";

    [ObservableProperty] public partial bool IsEnabled { get; set; }
    [ObservableProperty] public partial bool IsPendingUninstall { get; set; }

    internal PluginItemViewModel(
        PluginLoadResult result,
        bool isEnabled,
        bool hasSettings,
        Func<double, Control>? builtInIconFactory,
        string dataDirectory,
        IReadOnlyList<PluginContributionItem> contributions,
        IReadOnlyList<PluginDependencyItem> dependencies,
        Action<PluginItemViewModel, bool> onToggle,
        Action<PluginItemViewModel, bool> onUninstallToggle) {
        _onToggle = onToggle;
        _onUninstallToggle = onUninstallToggle;
        _builtInIconFactory = builtInIconFactory;
        Id = result.PluginId;
        Name = result.Manifest?.Name ?? result.PluginId;
        Version = result.Manifest?.Version ?? PluginApiVersion.Current.ToString();
        Author = result.Manifest?.Author;
        Description = result.Manifest?.Description;
        Url = result.Manifest?.Url;
        IsBuiltIn = result.IsBuiltIn;
        IsDevOverride = result.IsDevOverride;
        PluginDirectory = result.PluginDirectory;
        DataDirectory = dataDirectory;
        Status = result.Status;
        Error = result.Error;
        ErrorDetails = result.Exception?.ToString() ?? result.Error;
        HasSettings = hasSettings && result.Status == PluginLoadStatus.Loaded;
        Contributions = contributions;
        ContributionGroups = contributions
            .GroupBy(static i => i.Kind)
            .Select(static g => new PluginContributionGroup(g.Key, $"{g.Key} ({g.Count()})", g.ToArray()))
            .ToArray();
        Dependencies = dependencies;

        StatusLabel = result.IsDevOverride && result.Status == PluginLoadStatus.Loaded
            ? "开发覆盖"
            : result.Status switch {
                PluginLoadStatus.Loaded => result.IsBuiltIn ? "内置" : "已加载",
                PluginLoadStatus.Disabled => "已禁用",
                PluginLoadStatus.Incompatible => "API 不兼容",
                _ => "加载失败"
            };

        MetaLine = !string.IsNullOrWhiteSpace(Author)
            ? $"{Id}@{Version} by {Author}"
            : $"{Id}@{Version}";
        Summary = BuildSummary(contributions);

        IconBitmap = TryLoadIcon(result.PluginDirectory, result.Manifest?.Icon);
        ReadmeText = TryLoadReadme(result.PluginDirectory, result.Manifest?.Readme)
            ?? result.Manifest?.InlineReadme;
        EffectiveReadme = !string.IsNullOrWhiteSpace(ReadmeText)
            ? ReadmeText!
            : BuildFallbackReadme(Name, Description, Summary, IsBuiltIn);

        _suppressToggle = true;
        IsEnabled = isEnabled;
        IsPendingUninstall = !IsBuiltIn && !IsDevOverride && PluginLoader.IsMarkedForUninstall(PluginDirectory);
        _suppressToggle = false;
    }

    partial void OnIsEnabledChanged(bool value) {
        if (!_suppressToggle && CanToggle)
            _onToggle(this, value);
    }

    [RelayCommand]
    void ToggleUninstall() {
        if (!CanUninstall || PluginDirectory == null)
            return;
        var next = !IsPendingUninstall;
        PluginLoader.SetMarkedForUninstall(PluginDirectory, next);
        IsPendingUninstall = next;
        OnPropertyChanged(nameof(IsHealthy));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(UninstallButtonText));
        _onUninstallToggle(this, next);
    }

    [RelayCommand]
    void OpenPluginFolder() {
        if (HasPluginDirectory && PluginDirectory != null)
            OpenPath(PluginDirectory);
    }

    [RelayCommand]
    void OpenDataFolder() {
        try {
            Directory.CreateDirectory(DataDirectory);
            OpenPath(DataDirectory);
        } catch (Exception) { }
    }

    [RelayCommand]
    void OpenHomepage() {
        if (HasUrl && Uri.TryCreate(Url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) {
            OpenPath(uri.AbsoluteUri);
        }
    }

    static void OpenPath(string target) {
        try {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        } catch (Exception) { }
    }

    static string BuildSummary(IReadOnlyList<PluginContributionItem> items) {
        if (items.Count == 0)
            return "无注册内容";
        return string.Join(" · ", items
            .GroupBy(static i => i.Kind)
            .Select(static g => $"{g.Count()} 个{g.Key}"));
    }

    static Bitmap? TryLoadIcon(string? dir, string? iconRel) {
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        var path = Path.Combine(dir, string.IsNullOrWhiteSpace(iconRel) ? "icon.png" : iconRel);
        if (!File.Exists(path))
            return null;
        try {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        } catch (Exception) {
            return null;
        }
    }

    public Control CreateIconControl(double size) {
        // Built-in (code-registered) plugins can supply any custom Avalonia Control as icon;
        // externally loaded plugins continue to use their manifest icon file (e.g. icon.png).
        if (IsBuiltIn && _builtInIconFactory != null) {
            try {
                var ctrl = _builtInIconFactory(size);
                ctrl.HorizontalAlignment = HorizontalAlignment.Center;
                ctrl.VerticalAlignment = VerticalAlignment.Center;
                return ctrl;
            } catch (Exception) { }
        }
        if (IconBitmap != null) {
            return new Image {
                Source = IconBitmap,
                Stretch = Stretch.UniformToFill
            };
        }
        return new FluentIcon {
            Icon = Icon.PlugConnected,
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    static string BuildFallbackReadme(string name, string? description, string summary, bool isBuiltIn) {
        var intro = string.IsNullOrWhiteSpace(description)
            ? (isBuiltIn ? "Desuwa 内置模块。" : "此插件未附带 `README.md` 自述文档。")
            : description;
        return $"## {name}\n\n{intro}\n\n### 注册概览\n\n- {summary}";
    }

    static string? TryLoadReadme(string? dir, string? readmeRel) {
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        var path = Path.Combine(dir, string.IsNullOrWhiteSpace(readmeRel) ? "README.md" : readmeRel);
        if (!File.Exists(path))
            return null;
        try {
            var text = File.ReadAllText(path).Trim();
            return text.Length > 16_000 ? text[..16_000] + "\n…" : text;
        } catch (Exception) {
            return null;
        }
    }
}

public sealed partial class PluginsViewModel : ViewModelBase {
    readonly PluginLoader _loader;
    readonly AppSettings _settings;
    readonly Action _restart;
    readonly HashSet<string> _initialDisabled;
    readonly List<PluginItemViewModel> _allPlugins = [];
    bool _hasPendingInstallOrUninstall;

    public ObservableCollection<PluginItemViewModel> FilteredPlugins { get; } = [];

    public string PluginsDirectory => AppSettings.PluginsDirectory;
    public string ApiVersionText => $"框架 API v{PluginApiVersion.Current}";
    public string OverviewText { get; }
    public bool HasNoResults => FilteredPlugins.Count == 0;

    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial int FilterMode { get; set; } // 0=全部, 1=外部, 2=内置
    [ObservableProperty] public partial PluginItemViewModel? SelectedPlugin { get; set; }
    [ObservableProperty] public partial int DetailTabIndex { get; set; } // 0=概览, 1=设置, 2=依赖, 3=错误
    [ObservableProperty] public partial bool RestartRequired { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public bool IsOverviewTab => DetailTabIndex == 0;
    public bool IsSettingsTab => DetailTabIndex == 1;
    public bool IsDependenciesTab => DetailTabIndex == 2;
    public bool IsErrorTab => DetailTabIndex == 3;

    internal PluginsViewModel(PluginLoader loader, AppSettings settings, Action restart) {
        _loader = loader;
        _settings = settings;
        _restart = restart;
        _initialDisabled = new HashSet<string>(settings.DisabledPlugins, StringComparer.Ordinal);

        int loaded = 0, disabled = 0, issues = 0;
        foreach (var result in loader.Results) {
            if (result.Status == PluginLoadStatus.Loaded) loaded++;
            else if (result.Status == PluginLoadStatus.Disabled) disabled++;
            else issues++;

            var contributions = CollectContributions(loader.Registry, result.PluginId);
            var dependencies = CollectDependencies(loader, settings, result.Manifest);
            bool enabled = result.IsBuiltIn || result.IsDevOverride || !settings.DisabledPlugins.Contains(result.PluginId);
            bool hasSettings = loader.Registry.FindPluginSettings(result.PluginId) != null;
            var builtInIcon = result.IsBuiltIn ? ResolveBuiltInIconFactory(result.PluginId) : null;
            var dataDir = Path.Combine(AppSettings.PluginDataDirectory, result.PluginId);

            var item = new PluginItemViewModel(
                result, enabled, hasSettings, builtInIcon, dataDir, contributions, dependencies,
                OnPluginToggled, OnPluginUninstallToggled);
            _allPlugins.Add(item);
        }

        // Show external plugins first, then built-in plugins.
        _allPlugins.Sort(static (a, b) => {
            int c = a.IsBuiltIn.CompareTo(b.IsBuiltIn);
            return c != 0 ? c : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        });

        OverviewText = issues > 0
            ? $"已加载 {loaded} 个 · 已禁用 {disabled} 个 · 异常 {issues} 个"
            : disabled > 0
                ? $"已加载 {loaded} 个 · 已禁用 {disabled} 个"
                : $"已加载 {loaded} 个插件";

        ApplyFilter();
        SelectedPlugin = FilteredPlugins.FirstOrDefault();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnFilterModeChanged(int value) => ApplyFilter();

    partial void OnSelectedPluginChanged(PluginItemViewModel? value) {
        if (value == null) return;
        if (DetailTabIndex == 1 && !value.HasSettings)
            DetailTabIndex = 0;
        if (DetailTabIndex == 3 && !value.HasError)
            DetailTabIndex = 0;
    }

    partial void OnDetailTabIndexChanged(int value) {
        OnPropertyChanged(nameof(IsOverviewTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(IsDependenciesTab));
        OnPropertyChanged(nameof(IsErrorTab));
    }

    void ApplyFilter() {
        var query = SearchText.Trim();
        var prev = SelectedPlugin;
        FilteredPlugins.Clear();
        foreach (var item in _allPlugins) {
            if (FilterMode == 1 && item.IsBuiltIn) continue;
            if (FilterMode == 2 && !item.IsBuiltIn) continue;
            if (!string.IsNullOrEmpty(query) &&
                !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !(item.Author?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !(item.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                continue;
            FilteredPlugins.Add(item);
        }
        OnPropertyChanged(nameof(HasNoResults));
        if (prev != null && FilteredPlugins.Contains(prev))
            SelectedPlugin = prev;
        else
            SelectedPlugin = FilteredPlugins.FirstOrDefault();
    }

    void OnPluginToggled(PluginItemViewModel item, bool enabled) {
        if (enabled)
            _settings.DisabledPlugins.Remove(item.Id);
        else
            _settings.DisabledPlugins.Add(item.Id);
        _settings.Save();
        UpdateRestartRequired();
    }

    void OnPluginUninstallToggled(PluginItemViewModel item, bool pendingUninstall) {
        _hasPendingInstallOrUninstall = _allPlugins.Any(static p => p.IsPendingUninstall);
        UpdateRestartRequired();
    }

    internal void MarkPackageInstalled(PluginManifest manifest) {
        _hasPendingInstallOrUninstall = true;
        StatusMessage = $"已安装「{manifest.Name}」v{manifest.Version}，重启 Desuwa 后生效。";
        UpdateRestartRequired();
    }

    void UpdateRestartRequired() =>
        RestartRequired = _hasPendingInstallOrUninstall || !_settings.DisabledPlugins.SetEquals(_initialDisabled);

    [RelayCommand]
    void OpenPluginsDirectory() {
        try {
            Directory.CreateDirectory(PluginsDirectory);
            Process.Start(new ProcessStartInfo {
                FileName = PluginsDirectory,
                UseShellExecute = true
            });
        } catch (Exception) { }
    }

    [RelayCommand]
    void RestartApp() => _restart();

    static Func<double, Control>? ResolveBuiltInIconFactory(string pluginId) => pluginId switch {
        "desuwa.core" => static size => new FluentIcon { Icon = Icon.Sparkle, FontSize = size },
        "desuwa.host" => static size => new FluentIcon { Icon = Icon.WindowApps, FontSize = size },
        "desuwa.prefabs" => static size => new FluentIcon { Icon = Icon.Box, FontSize = size },
        "desuwa.recovery" => static size => new FluentIcon { Icon = Icon.ShieldTask, FontSize = size },
        _ => null
    };

    static IReadOnlyList<PluginContributionItem> CollectContributions(PluginRegistry registry, string pluginId) {
        string prefix = pluginId + ":";
        var list = new List<PluginContributionItem>();
        foreach (var reg in registry.Registrations) {
            if (!reg.Id.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            switch (reg) {
                case ElementRegistration el:
                    list.Add(new("组件", el.Catalog?.Name ?? el.Id, el.Id));
                    break;
                case ModifierRegistration mod:
                    list.Add(new("修饰器", mod.Catalog?.Name ?? mod.Id, mod.Id));
                    break;
                case DriverRegistration drv:
                    list.Add(new("驱动", drv.Label ?? drv.Id, drv.Id));
                    break;
                case ArrangementRegistration arr:
                    list.Add(new("布局", arr.ArrangementName ?? arr.Id, arr.Id));
                    break;
            }
        }
        foreach (var page in registry.Pages) {
            if (string.Equals(page.PluginId, pluginId, StringComparison.Ordinal))
                list.Add(new("页面", page.Title, page.Id));
        }
        return list;
    }

    static IReadOnlyList<PluginDependencyItem> CollectDependencies(PluginLoader loader, AppSettings settings, PluginManifest? manifest) {
        if (manifest == null || manifest.Dependencies.Count == 0)
            return [];
        var list = new List<PluginDependencyItem>(manifest.Dependencies.Count);
        foreach (var dep in manifest.Dependencies) {
            if (loader.IsLoaded(dep))
                list.Add(new(dep, "已加载", IsLoaded: true, IsMissing: false));
            else if (settings.DisabledPlugins.Contains(dep))
                list.Add(new(dep, "已禁用", IsLoaded: false, IsMissing: false));
            else
                list.Add(new(dep, "缺失", IsLoaded: false, IsMissing: true));
        }
        return list;
    }
}
