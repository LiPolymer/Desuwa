using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Microsoft.Extensions.Logging;

namespace Desuwa.ViewModels;

internal sealed partial class LogViewModel : ViewModelBase, IDisposable {
    readonly RollingFileLoggerProvider _provider;
    readonly IExperienceSettings _experience;
    bool _disposed;
    const string All = "全部来源";
    const string PluginPrefix = "插件 · ";
    IReadOnlyList<LogEntry> _snapshot = [];
    bool _visible;
    int _dirty;

    public ObservableCollection<LogEntry> Rows { get; } = [];
    public ObservableCollection<string> Sources { get; } = [All];
    public ObservableCollection<string> Levels { get; } = ["全部级别", "信息", "警告", "错误", "严重"];
    static readonly LogLevel[] LevelMap = [LogLevel.None, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical, LogLevel.Debug];

    internal LogViewModel(RollingFileLoggerProvider provider, IExperienceSettings experience) {
        _provider = provider;
        _experience = experience;
        SyncLevels();
        experience.PropertyChanged += OnExperiencePropertyChanged;
    }

    void OnExperiencePropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(IExperienceSettings.DevMode)) SyncLevels();
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        SetVisible(false);
        _experience.PropertyChanged -= OnExperiencePropertyChanged;
    }

    void SyncLevels() {
        int debugIndex = LevelMap.Length - 1;
        if (_experience.DevMode && Levels.Count == debugIndex) {
            Levels.Add("调试");
        } else if (!_experience.DevMode && Levels.Count > debugIndex) {
            if (Level == debugIndex) Level = 0;
            Levels.RemoveAt(debugIndex);
        }
        if (_snapshot.Count != 0) UpdateSources();
    }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial string Source { get; set; } = All;
    [ObservableProperty] public partial int Level { get; set; }
    [ObservableProperty] public partial bool Paused { get; set; }
    [ObservableProperty] public partial bool Follow { get; set; } = true;
    [ObservableProperty] public partial string Status { get; set; } = "";
    public string CountLabel => $"{(Paused ? "已暂停" : "实时更新")} · {Rows.Count} / {_snapshot.Count} 条";
    public bool HasRows => Rows.Count != 0;

    partial void OnSearchChanged(string value) => Filter();
    partial void OnSourceChanged(string value) => Filter();
    partial void OnLevelChanged(int value) => Filter();
    partial void OnPausedChanged(bool value) {
        if (!value) Refresh();
        OnPropertyChanged(nameof(CountLabel));
    }

    internal void ShowPlugin(string id) {
        var source = PluginPrefix + id;
        if (!Sources.Contains(source)) Sources.Add(source);
        Search = "";
        Level = 0;
        Source = source;
        Paused = false;
        Follow = true;
        Status = "";
    }

    internal void SetVisible(bool visible) {
        if (_visible == visible) return;
        _visible = visible;
        if (visible) {
            _provider.EntryWritten += MarkDirty;
            _dirty = 1;
            Refresh();
        } else _provider.EntryWritten -= MarkDirty;
    }

    // Producers may run on arbitrary threads. The UI takes one bounded snapshot per dirty tick.
    void MarkDirty(LogEntry _) => Interlocked.Exchange(ref _dirty, 1);

    internal void Refresh() {
        if (!_visible || Paused || Interlocked.Exchange(ref _dirty, 0) == 0) return;
        _snapshot = _provider.GetRecentEntries();
        UpdateSources();
    }

    void UpdateSources() {
        var sources = new HashSet<string>(StringComparer.Ordinal) { All, Source };
        foreach (var row in _snapshot) {
            if (!_experience.DevMode && row.Level < LogLevel.Information) continue;
            sources.Add(row.Category);
            if (row.PluginId != null) sources.Add(PluginPrefix + row.PluginId);
        }
        for (int i = Sources.Count - 1; i > 0; i--)
            if (!sources.Contains(Sources[i])) Sources.RemoveAt(i);
        sources.ExceptWith(Sources);
        foreach (var source in sources.Order(StringComparer.Ordinal)) Sources.Add(source);
        Filter();
    }

    void Filter() {
        var query = Search.Trim();
        var plugin = Source.StartsWith(PluginPrefix, StringComparison.Ordinal) ? Source[PluginPrefix.Length..] : null;
        int index = 0;
        foreach (var row in _snapshot) {
            if (!_experience.DevMode && row.Level < LogLevel.Information) continue;
            if (Level > 0 && row.Level != LevelMap[Level]) continue;
            if (plugin != null ? plugin != row.PluginId : Source != All && Source != row.Category) continue;
            if (query.Length != 0 && !row.Category.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.Message.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                row.Context?.Contains(query, StringComparison.OrdinalIgnoreCase) != true &&
                row.Exception?.Contains(query, StringComparison.OrdinalIgnoreCase) != true) continue;
            // Keep surviving items and their selection when the ring rolls over.
            while (index < Rows.Count && !ReferenceEquals(Rows[index], row)) Rows.RemoveAt(index);
            if (index == Rows.Count) Rows.Add(row);
            index++;
        }
        while (Rows.Count > index) Rows.RemoveAt(Rows.Count - 1);
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(HasRows));
    }

    internal string CopyText() => string.Join(Environment.NewLine, Rows.Select(row => row.Line));

    internal static string Scrub(string text) => Telemetry.Scrub(Secrets().Replace(Paths().Replace(text, "<path>"), "$1<redacted>"));

    [GeneratedRegex(@"(?:\b[a-z]:[\\/]|\\\\|/Users/|/home/)[^\r\n]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Paths();

    [GeneratedRegex("""(\b(?:authorization|cookie|password|passwd|secret|api[_-]?key|(?:access[_-]?|refresh[_-]?)?token)["']?\s*[:=]\s*|\bBearer\s+)[^\r\n]*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secrets();
}
