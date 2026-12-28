using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Services;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;

namespace Desuwa.ViewModels;

public sealed record PluginContributionItem(string Kind, string Name, string Id);

public sealed record PluginContributionGroup(string Kind, string Header, IReadOnlyList<PluginContributionItem> Items);

public sealed record PluginDependencyItem(string Id, string StatusLabel, bool IsLoaded, bool IsMissing);

public sealed record PluginIconDescriptor(string? ImagePath, Icon? BuiltInIcon, string? ResourceGeometryKey = null) {
    public static readonly PluginIconDescriptor Default = new(null, FluentIcons.Common.Icon.PlugConnected);
}

public sealed partial class PluginItemViewModel : ViewModelBase {
    readonly PluginsViewModel _owner;
    readonly PluginManifest? _manifest;
    bool _enabled;
    internal PluginCandidate? Installed { get; }
    internal PluginChange? Pending { get; }
    internal PluginLoadResult? Runtime { get; }
    internal PluginManifest? Manifest => _manifest;
    internal string Key { get; }
    public string Id { get; }
    public string Name => _manifest?.Name ?? Id;
    public string Version => _manifest?.Version ?? "";
    public string? Author => _manifest?.Author;
    public string? Description => _manifest?.Description;
    public string? Url => _manifest?.Url;
    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);
    public bool IsBuiltIn => Runtime?.IsBuiltIn == true;
    public bool IsDevOverride => Runtime?.IsDevOverride == true;
    public bool CanToggle => _owner.CanManage && !IsBuiltIn && !IsDevOverride &&
        Status is not (PluginLoadStatus.Conflict or PluginLoadStatus.Shadowed) &&
        (Installed != null || Pending?.Kind == PluginChangeKind.Install) && Pending?.Kind != PluginChangeKind.Remove;
    public bool CanUninstall => _owner.CanManage && !IsBuiltIn && !IsDevOverride &&
        (Pending == null ? Installed != null : Pending.Phase == PluginChangePhase.Pending);
    public string? PluginDirectory { get; }
    public string? Location => IsBuiltIn ? null : PluginDirectory;
    public string? BlockingReason => Pending?.Error;
    public bool HasPluginDirectory => !string.IsNullOrWhiteSpace(PluginDirectory) && Directory.Exists(PluginDirectory);
    public string? DataDirectory { get; }
    public bool HasDataDirectory => DataDirectory != null;
    internal PluginLoadStatus? Status => Runtime?.Status;
    public string StatusLabel => Status switch {
        PluginLoadStatus.Loaded => IsBuiltIn ? "内置" : IsDevOverride ? "开发覆盖" : "已加载",
        PluginLoadStatus.Disabled => "已禁用",
        PluginLoadStatus.Incompatible => "API 不兼容",
        PluginLoadStatus.Conflict => "ID 冲突",
        PluginLoadStatus.Shadowed => "开发版覆盖中",
        PluginLoadStatus.SafeMode => "安全模式跳过",
        PluginLoadStatus.Failed => "加载失败",
        _ => Installed == null ? "未安装" : "未加载"
    };
    public string? ChangeLabel { get; }
    public bool HasChange => ChangeLabel != null;
    public string? ErrorDetails { get; }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorDetails);
    public string Summary { get; }
    public string MetaLine => !string.IsNullOrWhiteSpace(Author) ? $"{Id}@{Version} by {Author}" : $"{Id}@{Version}";
    public string VersionTag => Version.Length == 0 ? "" : $"v{Version}";
    public string ListSubtitle => ChangeLabel ?? Description ?? MetaLine;
    public string EffectiveReadme => field ??= TryLoadReadme(PluginDirectory, _manifest?.Readme) ?? _manifest?.InlineReadme
        ?? BuildFallbackReadme(Name, Description, Summary, IsBuiltIn);
    public PluginIconDescriptor Icon { get; }
    public IReadOnlyList<PluginContributionGroup> ContributionGroups { get; }
    public bool HasContributions => ContributionGroups.Count > 0;
    public IReadOnlyList<PluginDependencyItem> Dependencies { get; }
    public bool HasDependencies => Dependencies.Count > 0;
    public bool IsHealthy => Status == PluginLoadStatus.Loaded;
    public bool IsWarning => !IsFailed && !IsHealthy;
    public bool IsFailed => Status is PluginLoadStatus.Failed or PluginLoadStatus.Conflict || Runtime == null && Pending == null && HasError;
    public string UninstallButtonText => Pending == null ? "移除" : "撤销变更";
    public bool IsEnabled {
        get => _enabled;
        set {
            if (_enabled == value || !CanToggle) return;
            if (_owner.Toggle(this, value)) _enabled = value;
            OnPropertyChanged();
        }
    }

    internal PluginItemViewModel(PluginsViewModel owner, PluginLoadResult? runtime, PluginCandidate? installed,
        PluginChange? pending, PluginChange? last, string key, bool enabled,
        PluginIconDescriptor? builtInIcon, string dataRoot, IReadOnlyList<PluginContributionItem> contributions,
        IReadOnlyList<PluginDependencyItem> dependencies) {
        _owner = owner;
        _enabled = enabled;
        Runtime = runtime;
        Installed = installed;
        Pending = pending;
        Key = key;
        _manifest = installed?.Manifest ?? runtime?.Manifest ?? pending?.Next ?? last?.Next ?? last?.Previous;
        Id = _manifest?.Id ?? runtime!.PluginId;
        PluginDirectory = installed?.Directory ?? runtime?.PluginDirectory;
        if (runtime?.Manifest != null || installed != null) DataDirectory = Path.Combine(dataRoot, Id);
        ChangeLabel = pending switch {
            { Phase: PluginChangePhase.Rollback } => "重启后回滚",
            { Phase: PluginChangePhase.Trial } => "正在确认启动",
            { Kind: PluginChangeKind.Remove } => "重启后移除",
            { Kind: PluginChangeKind.Install } => $"待安装 v{pending.Next!.Version}",
            { Kind: PluginChangeKind.Update } => $"待更新 v{pending.Previous!.Version} → v{pending.Next!.Version}",
            _ when last != null => last.Previous == null ? "安装失败，已撤回" : "已回滚",
            _ => null
        };
        ErrorDetails = string.Join(Environment.NewLine, new[] { runtime?.Exception?.ToString() ?? runtime?.Error,
            pending?.Error, last == null ? null : $"上次变更 v{last.Next?.Version ?? last.Previous?.Version}：{last.Error}" }
            .Where(e => !string.IsNullOrWhiteSpace(e)).Distinct());
        ContributionGroups = contributions.GroupBy(i => i.Kind)
            .Select(g => new PluginContributionGroup(g.Key, $"{g.Key} ({g.Count()})", g.ToArray())).ToArray();
        Dependencies = dependencies;
        Summary = BuildSummary(contributions);
        Icon = builtInIcon ?? new PluginIconDescriptor(_manifest == null ? null : ResolveIconPath(PluginDirectory, _manifest.Icon), null);
    }

    [RelayCommand]
    void ToggleUninstall() {
        if (CanUninstall) _owner.Change(this);
    }

    [RelayCommand]
    void OpenPluginFolder() {
        if (HasPluginDirectory && PluginDirectory != null)
            ShellLauncher.Open(PluginDirectory, _owner.Log);
    }

    [RelayCommand]
    void OpenDataFolder() {
        if (DataDirectory == null) return;
        try {
            if (!Directory.CreateDirectory(DataDirectory).Attributes.HasFlag(FileAttributes.ReparsePoint))
                ShellLauncher.Open(DataDirectory, _owner.Log);
        } catch (Exception ex) {
            _owner.Log.LogWarning(ex, "Failed to open plugin data directory '{Directory}'.", DataDirectory);
        }
    }

    [RelayCommand]
    void OpenHomepage() {
        if (HasUrl)
            ShellLauncher.OpenUrl(Url, _owner.Log);
    }

    static string BuildSummary(IReadOnlyList<PluginContributionItem> items) {
        if (items.Count == 0)
            return "无注册内容";
        return string.Join(" · ", items
            .GroupBy(static i => i.Kind)
            .Select(static g => $"{g.Count()} 个{g.Key}"));
    }

    static string? ResolveIconPath(string? dir, string? iconRel) {
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        var path = Path.Combine(dir, string.IsNullOrWhiteSpace(iconRel) ? "icon.png" : iconRel);
        return File.Exists(path) ? path : null;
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

public sealed partial class PluginsViewModel : ViewModelBase, IDisposable {
    internal readonly ILogger Log = AppLogging.CreateLogger<PluginsViewModel>();
    readonly PluginLoader _loader;
    readonly AppSettings _settings;
    readonly Action _restart;
    readonly HashSet<string> _initialDisabled;
    readonly List<PluginItemViewModel> _allPlugins = [];
    readonly PluginStartup _startup;
    bool _disposed;
    internal PluginInstallStore Store => _startup.Store;
    public bool CanManage => !Store.ReadOnly;
    public bool SafeMode => _startup.SafeMode;
    public string RecoveryMessage => Store.ReadOnly ? "当前为只读安全模式。" :
        "仅加载内置插件，未自动恢复壁纸。可在此管理外部插件，然后重启。";

    public ObservableCollection<PluginItemViewModel> FilteredPlugins { get; } = [];

    public string PluginsDirectory => Store.Plugins;
    [ObservableProperty] public partial string OverviewText { get; private set; } = "";
    public bool HasNoResults => FilteredPlugins.Count == 0;

    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial int FilterMode { get; set; } // 0=全部, 1=外部, 2=内置
    [ObservableProperty] public partial PluginItemViewModel? SelectedPlugin { get; set; }
    [ObservableProperty] public partial int DetailTabIndex { get; set; } // 0=概览, 1=依赖, 2=错误, 3=检查
    [ObservableProperty] public partial bool RestartRequired { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public bool IsOverviewTab => DetailTabIndex == 0;
    public bool IsDependenciesTab => DetailTabIndex == 1;
    public bool IsErrorTab => DetailTabIndex == 2;
    public IExperienceSettings Experience => _settings.Experience;
    public bool IsInspectionTab => DetailTabIndex == 3 && Experience.DevMode;

    public string? Inspection {
        get {
            if (!IsInspectionTab || SelectedPlugin is not { } item) return null;
            var text = new StringBuilder();
            text.AppendLine($"{item.Id}  ·  {item.StatusLabel}");
            if (item.Runtime?.EntryType is { } type) {
                var assembly = type.Assembly;
                text.AppendLine($"入口类型：{type.FullName}")
                    .AppendLine($"程序集：{assembly.FullName}")
                    .AppendLine($"加载上下文：{AssemblyLoadContext.GetLoadContext(assembly)?.Name}")
                    .AppendLine($"位置：{assembly.Location}");
                text.AppendLine().AppendLine("注册内容");
                foreach (var reg in _loader.Registry.Registrations)
                    if (reg.PluginId == item.Id) text.AppendLine($"{reg.Id} → {reg.ModelType.FullName}");
                foreach (var page in _loader.Registry.Pages)
                    if (page.PluginId == item.Id) text.AppendLine($"{page.Id} → {page.Title}");
                foreach (var sp in _loader.Registry.SettingsPages)
                    if (sp.PluginId == item.Id) text.AppendLine($"设置页：{sp.Id} → {sp.Title} ({sp.Placement})");
                foreach (var prefab in _loader.Registry.Prefabs)
                    if (IsPrefabFromPlugin(prefab, item.Id))
                        text.AppendLine($"预置：{prefab.Info.PluginKey ?? prefab.Info.Id.ToString()} → {prefab.Info.Name} ({prefab.Info.Kind})");
                foreach (var (contract, scope, owned) in _loader.Registry.GetPluginServices(item.Id))
                    text.AppendLine($"{contract.FullName} · {scope} · {(owned ? "容器持有" : "外部实例")}");
                text.AppendLine().AppendLine("程序集引用（声明版本）");
                foreach (var reference in assembly.GetReferencedAssemblies().OrderBy(a => a.Name, StringComparer.Ordinal))
                    text.AppendLine($"{reference.Name}  {reference.Version}");
            }
            if (item.Manifest != null) text.AppendLine().AppendLine("插件清单").AppendLine(item.Manifest.ToJson());
            return text.ToString();
        }
    }

    internal PluginsViewModel(PluginLoader loader, AppSettings settings, Action restart, PluginStartup startup) {
        _loader = loader;
        _settings = settings;
        Experience.PropertyChanged += OnExperiencePropertyChanged;
        _restart = restart;
        _startup = startup;
        _initialDisabled = new(settings.DisabledPlugins, StringComparer.Ordinal);
        startup.Updated += OnBootCompleted;
        Refresh();
        StatusMessage = string.Join(Environment.NewLine, Store.Notices);
    }

    void OnExperiencePropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(IExperienceSettings.DevMode) && !Experience.DevMode && DetailTabIndex == 3)
            DetailTabIndex = 0;
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        Experience.PropertyChanged -= OnExperiencePropertyChanged;
        _startup.Updated -= OnBootCompleted;
    }

    void OnBootCompleted() {
        _startup.Updated -= OnBootCompleted;
        if (_allPlugins.Any(p => p.Pending?.Phase == PluginChangePhase.Trial)) Refresh();
        if (Store.Notices.Count > 0) StatusMessage = string.Join(Environment.NewLine, Store.Notices);
    }

    static string RowKey(PluginLoadResult r) => r.IsBuiltIn ? "builtin:" + r.PluginId :
        (r.IsDevOverride ? "dev:" : "installed:") + r.PluginDirectory;

    void Refresh(string? target = null) {
        var selected = target ?? SelectedPlugin?.Key;
        var changes = Store.ReadChanges();
        var rows = new Dictionary<string, PluginLoadResult?>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _loader.Results) rows[RowKey(r)] = r;
        var installed = _startup.Discovery.Candidates.Where(c => c.Origin == PluginOrigin.Installed)
            .ToDictionary(c => "installed:" + c.Directory, StringComparer.OrdinalIgnoreCase);
        string Key(string folder) => "installed:" + Path.Combine(PluginsDirectory, folder);
        var pending = changes.Where(c => c.Phase != PluginChangePhase.Committed)
            .ToDictionary(c => Key(c.Folder), StringComparer.OrdinalIgnoreCase);
        foreach (var key in installed.Keys.Concat(pending.Keys).Concat(Store.LastResults.Keys.Select(Key))) rows.TryAdd(key, null);
        _allPlugins.Clear();
        foreach (var (key, runtime) in rows) {
            var candidate = installed.GetValueOrDefault(key);
            var op = pending.GetValueOrDefault(key);
            var last = key.StartsWith("installed:", StringComparison.Ordinal) ? Store.LastResults.GetValueOrDefault(Path.GetFileName(key)) : null;
            var manifest = candidate?.Manifest ?? runtime?.Manifest ?? op?.Next ?? last?.Next ?? last?.Previous;
            var id = manifest?.Id ?? runtime!.PluginId;
            bool loaded = runtime?.Status == PluginLoadStatus.Loaded;
            _allPlugins.Add(new(this, runtime, candidate, op, last, key,
                runtime is { IsBuiltIn: true } or { IsDevOverride: true } || !_settings.DisabledPlugins.Contains(id),
                runtime?.IsBuiltIn == true ? ResolveBuiltInIcon(id) : null, _startup.DataRoot,
                loaded ? CollectContributions(_loader.Registry, id) : [], CollectDependencies(manifest, changes)));
        }
        _allPlugins.Sort(static (a, b) => {
            int c = a.IsBuiltIn.CompareTo(b.IsBuiltIn);
            return c != 0 ? c : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        });
        OverviewText = $"已加载 {_allPlugins.Count(p => p.IsHealthy)} 个 · 待变更 {pending.Count} 个 · 异常 {_allPlugins.Count(p => p.IsFailed || p.Status == PluginLoadStatus.Incompatible)} 个";
        ApplyFilter();
        if (target != null && !FilteredPlugins.Any(p => p.Key == target)) {
            FilterMode = 0;
            SearchText = "";
        }
        SelectedPlugin = FilteredPlugins.FirstOrDefault(p => p.Key == selected) ?? FilteredPlugins.FirstOrDefault();
        UpdateRestartRequired();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnFilterModeChanged(int value) => ApplyFilter();

    partial void OnSelectedPluginChanged(PluginItemViewModel? value) {
        OnPropertyChanged(nameof(Inspection));
        if (value == null) return;
        if (DetailTabIndex == 2 && !value.HasError)
            DetailTabIndex = 0;
    }

    partial void OnDetailTabIndexChanged(int value) {
        OnPropertyChanged(nameof(IsOverviewTab));
        OnPropertyChanged(nameof(IsDependenciesTab));
        OnPropertyChanged(nameof(IsErrorTab));
        OnPropertyChanged(nameof(IsInspectionTab));
        OnPropertyChanged(nameof(Inspection));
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

    internal bool Toggle(PluginItemViewModel item, bool enabled) {
        void Set(bool active) {
            if (active) _settings.DisabledPlugins.Remove(item.Id);
            else _settings.DisabledPlugins.Add(item.Id);
        }
        Set(enabled);
        try { _settings.SaveChecked(_startup.SettingsPath); }
        catch (Exception ex) when (PluginInstallStore.StorageError(ex)) {
            Set(!enabled);
            Log.LogWarning(ex, "Failed to persist plugin toggle for '{PluginId}'.", item.Id);
            StatusMessage = $"无法保存启用状态：{ex.Message}";
            return false;
        }
        Log.LogInformation("Plugin '{PluginId}' {State} (restart required).", item.Id, enabled ? "enabled" : "disabled");
        StatusMessage = null;
        UpdateRestartRequired();
        return true;
    }

    internal void Change(PluginItemViewModel row) {
        try {
            if (row.Pending != null) {
                Store.Cancel(row.Pending.Key);
                Log.LogInformation("Cancelled pending change for plugin '{PluginId}'.", row.Id);
            } else {
                Store.StageRemoval(row.Installed!);
                Log.LogInformation("Staged removal for plugin '{PluginId}'.", row.Id);
            }
            StatusMessage = null;
            Refresh(row.Key);
        } catch (Exception ex) when (PluginInstallStore.StorageError(ex)) {
            Log.LogWarning(ex, "Failed to change plugin '{PluginId}'.", row.Id);
            StatusMessage = $"无法变更插件：{ex.Message}";
        }
    }

    internal string DescribeInstall(PluginManifest manifest) {
        var op = Store.PlanInstall(manifest, _startup.Discovery, _startup.BuiltIns);
        var versions = op.Previous == null ? $"v{manifest.Version}" : $"替换 v{op.Previous.Version} → v{manifest.Version}";
        var info = $"{manifest.Id} · {versions}";
        foreach (var dep in CollectDependencies(manifest, Store.ReadChanges())) {
            if (_settings.DisabledPlugins.Contains(dep.Id)) info += $"\n依赖 {dep.Id} 已禁用";
            else if (!dep.IsLoaded) info += $"\n依赖 {dep.Id}：{dep.StatusLabel}";
        }
        return info;
    }

    internal async Task StageAsync(string path, PluginManifest manifest, CancellationToken token) {
        var builtIns = _startup.BuiltIns;
        var op = await Task.Run(() => Store.StageAsync(path, manifest, _startup.Discovery, builtIns, token), token);
        Log.LogInformation("Staged plugin '{PluginId}' v{Version} ({Kind}).", manifest.Id, manifest.Version, op.Kind);
        StatusMessage = null;
        Refresh("installed:" + Path.Combine(PluginsDirectory, op.Folder));
    }

    void UpdateRestartRequired() => RestartRequired = _allPlugins.Any(p => p.Pending?.Phase is PluginChangePhase.Pending or PluginChangePhase.Rollback) ||
        !_settings.DisabledPlugins.SetEquals(_initialDisabled);

    [RelayCommand]
    void OpenPluginsDirectory() {
        try {
            Directory.CreateDirectory(PluginsDirectory);
            ShellLauncher.Open(PluginsDirectory, Log);
        } catch (Exception ex) {
            Log.LogWarning(ex, "Failed to open plugins directory '{Directory}'.", PluginsDirectory);
        }
    }

    [RelayCommand]
    void RestartApp() => _restart();

    static PluginIconDescriptor? ResolveBuiltInIcon(string pluginId) => pluginId switch {
        "desuwa.core" => new(null, Icon.Sparkle),
        "desuwa.host" => new(null, Icon.WindowApps),
        "desuwa.framework" => new(null, null, "DesuwaLogoGeometry"),
        _ => null
    };

    static bool IsPrefabFromPlugin(PluginPrefab prefab, string pluginId) =>
        prefab.Info.PluginKey is { } key &&
        key.Length > pluginId.Length + 1 &&
        key.StartsWith(pluginId, StringComparison.Ordinal) &&
        key[pluginId.Length] == ':';

    static IReadOnlyList<PluginContributionItem> CollectContributions(PluginRegistry registry, string pluginId) {
        var list = new List<PluginContributionItem>();
        foreach (var reg in registry.Registrations) {
            if (reg.PluginId != pluginId)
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
        foreach (var sp in registry.SettingsPages) {
            if (string.Equals(sp.PluginId, pluginId, StringComparison.Ordinal))
                list.Add(new("设置页", sp.Title, sp.Id));
        }
        foreach (var prefab in registry.Prefabs) {
            if (IsPrefabFromPlugin(prefab, pluginId))
                list.Add(new("预置", prefab.Info.Name, prefab.Info.PluginKey ?? prefab.Info.Id.ToString()));
        }
        return list;
    }

    IReadOnlyList<PluginDependencyItem> CollectDependencies(PluginManifest? manifest, IReadOnlyList<PluginChange> changes) {
        if (manifest == null || manifest.Dependencies.Count == 0) return [];
        return manifest.Dependencies.Select(id => {
            var result = _loader.Results.FirstOrDefault(r => r.PluginId == id && r.Status != PluginLoadStatus.Shadowed);
            string label = result?.Status switch {
                PluginLoadStatus.Loaded => "已加载",
                PluginLoadStatus.Disabled => "已禁用",
                PluginLoadStatus.Incompatible => "API 不兼容",
                PluginLoadStatus.Conflict => "ID 冲突",
                PluginLoadStatus.Failed => "加载失败",
                PluginLoadStatus.SafeMode => "安全模式跳过",
                _ when changes.Any(c => c.Id == id && c.Next != null) => "待安装",
                _ => "缺失"
            };
            return new PluginDependencyItem(id, label, result?.Status == PluginLoadStatus.Loaded, label == "缺失");
        }).ToArray();
    }
}
