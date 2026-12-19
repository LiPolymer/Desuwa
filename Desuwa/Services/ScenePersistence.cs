using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

public sealed partial class ScenePersistence : ObservableObject, IDisposable {
    readonly SceneSerializer _serializer;
    readonly SceneFile? _file;
    readonly SceneObserver? _observer;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    Task? _writing;
    long _revision;
    long _saved;
    long _writingRevision;
    bool _queued;

    internal SceneDocument Document { get; }
    internal event Action? Saved;
    internal bool IsReadOnly => IsUnavailable || _file is { IsReadOnly: true };
    internal bool IsUnavailable { get; }
    internal bool IsSaving => _writing != null;
    internal long SavedRevision => _saved;
    public string? Notice { get; }
    [ObservableProperty] public partial string SaveStatus { get; private set; } = "已保存";
    [ObservableProperty] public partial string? Failure { get; private set; }

    internal ScenePersistence(string? path, PluginRegistry registry) {
        _serializer = new SceneSerializer(registry);
        _file = path == null ? null : new SceneFile(path, _serializer);
        var loaded = _file?.Load(out _);
        IsUnavailable = loaded == null;
        Document = loaded ?? SceneTemplates.Blank();
        Notice = _file?.Notice;
        if (IsUnavailable && Notice == null)
            Notice = path == null ? "未找到可用场景。请在壁纸库中恢复或新建壁纸。" : $"场景和备份均不存在：{path}";
        if (Document.MissingTypes.Count > 0)
            Notice = $"{Notice} 缺少插件类型：{string.Join("、", Document.MissingTypes)}。已保留原始数据。".TrimStart();
        if (IsReadOnly) {
            SaveStatus = "只读";
            return;
        }
        _observer = new SceneObserver(Document, OnChanged);
        _observer.Arm();
        _timer.Tick += OnTimer;
    }

    void OnChanged() {
        _revision++;
        SaveStatus = "待保存";
        _timer.Start();
    }

    void OnTimer(object? sender, EventArgs e) => Save();

    // Snapshot on the UI thread; only the immutable bytes cross to the single writer.
    [RelayCommand]
    internal void Save() {
        _timer.Stop();
        if (IsReadOnly || _revision == _saved)
            return;
        if (_writing != null) {
            _queued = _revision != _writingRevision;
            return;
        }
        _observer!.Arm();
        byte[] snapshot;
        try {
            snapshot = _serializer.Serialize(Document);
        } catch (JsonException ex) {
            Failed(ex);
            return;
        }
        SaveStatus = "保存中";
        _writingRevision = _revision;
        _writing = Task.Run(() => _file!.Save(snapshot));
        ObserveCompletion(_writing);
    }

    async void ObserveCompletion(Task write) {
        await write.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        // Flush can finish this exact write before its UI continuation runs.
        if (write == _writing) {
            Complete(write);
            if (_queued) {
                _queued = false;
                Save();
            }
        }
    }

    void Complete(Task write) {
        _writing = null;
        try {
            write.GetAwaiter().GetResult();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Failed(ex);
            return;
        }
        _saved = _writingRevision;
        Failure = null;
        SaveStatus = _saved == _revision ? "已保存" : "待保存";
        if (_saved == _revision)
            Saved?.Invoke();
    }

    void Failed(Exception error) {
        Failure = $"场景未保存：{error.Message}";
        SaveStatus = "保存失败";
    }

    internal bool Flush() {
        _timer.Stop();
        _queued = false;
        if (_writing != null)
            Complete(_writing);
        if (_saved != _revision) {
            Save();
            if (_writing != null)
                Complete(_writing);
        }
        return _saved == _revision;
    }

    public void Dispose() {
        _timer.Stop();
        _timer.Tick -= OnTimer;
        _observer?.Dispose();
    }
}
