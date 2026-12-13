using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;

namespace Desuwa.CorePlugin.Sources.Directory;

public sealed class DirectoryWatcher : IDisposable {
    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    readonly Dictionary<string, Feed> _feeds = new(PathComparer);
    public int DirectoryCount => _feeds.Count;

    internal static string? Normalize(string path) {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;
        try {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        } catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) {
            return null;
        }
    }

    internal Feed Subscribe(string path, Action<Feed, DirectorySnapshot> listener) {
        if (!_feeds.TryGetValue(path, out var feed))
            _feeds.Add(path, feed = new Feed(path));
        feed.Changed += listener;
        return feed;
    }

    internal void Unsubscribe(Feed feed, Action<Feed, DirectorySnapshot> listener) {
        feed.Changed -= listener;
        if (!feed.HasListeners) {
            _feeds.Remove(feed.Path);
            feed.Dispose();
        }
    }

    public void Dispose() {
        foreach (var feed in _feeds.Values)
            feed.Dispose();
        _feeds.Clear();
    }

    // Subscribers, the cache, and the feed table live on the UI thread. A single worker
    // owns the watcher and serializes all scans, including recovery after an overflow.
    internal sealed class Feed : IDisposable {
        const int RetryMs = 3000;
        readonly CancellationTokenSource _stop = new();
        readonly SemaphoreSlim _wake = new(0, 1);
        int _revision, _pending, _restart;
        int _publishedRevision;
        DirectorySnapshot? _current;

        internal string Path { get; }
        internal event Action<Feed, DirectorySnapshot>? Changed;
        internal bool HasListeners => Changed is not null;
        internal DirectorySnapshot? Current => _publishedRevision == Volatile.Read(ref _revision) ? _current : null;

        internal Feed(string path) {
            Path = path;
            var token = _stop.Token;
            _ = Task.Run(() => RunAsync(token), token);
        }

        internal void Refresh() {
            Interlocked.Increment(ref _revision);
            if (Interlocked.Exchange(ref _pending, 1) == 0)
                _wake.Release();
        }

        void OnChanged(object sender, FileSystemEventArgs e) => Refresh();

        void OnError(object sender, ErrorEventArgs e) {
            Volatile.Write(ref _restart, 1);
            Refresh();
        }

        async Task RunAsync(CancellationToken token) {
            try {
                while (!token.IsCancellationRequested) {
                    var revision = Volatile.Read(ref _revision);
                    try {
                        Volatile.Write(ref _restart, 0);
                        var root = DirectorySnapshot.RootIdentity(Path);
                        using var watcher = new FileSystemWatcher(Path) {
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime |
                                           NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes
                        };
                        watcher.Created += OnChanged;
                        watcher.Deleted += OnChanged;
                        watcher.Renamed += OnChanged;
                        watcher.Changed += OnChanged;
                        watcher.Error += OnError;
                        token.ThrowIfCancellationRequested();
                        watcher.EnableRaisingEvents = true;
                        using var cancel = token.Register(watcher.Dispose);
                        while (!token.IsCancellationRequested) {
                            revision = Volatile.Read(ref _revision);
                            if (Volatile.Read(ref _restart) != 0)
                                break;
                            Queue(DirectorySnapshot.Read(Path, token), revision, token);
                            if (!await WaitForChangeAsync(root, token))
                                break;
                        }
                    } catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception
                                                  or ArgumentException or NotSupportedException) {
                        var error = e switch {
                            UnauthorizedAccessException => "没有权限读取此文件夹。",
                            DirectoryNotFoundException or ArgumentException => "文件夹不可用，将自动重试。",
                            _ => $"无法读取文件夹：{e.Message}"
                        };
                        Queue(new DirectorySnapshot(ReadOnlyDictionary<string, DirectoryEntry>.Empty, error), revision, token);
                        if (await _wake.WaitAsync(RetryMs, token))
                            Volatile.Write(ref _pending, 0);
                    }
                }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        async Task<bool> WaitForChangeAsync(string? root, CancellationToken token) {
            while (!await _wake.WaitAsync(RetryMs, token)) {
                // Renaming the root itself need not raise an event inside it. Probe only
                // the root, not every child, when the directory is otherwise idle.
                var current = DirectorySnapshot.RootIdentity(Path);
                if (root != current || (current is null && !System.IO.Directory.Exists(Path))) {
                    Interlocked.Increment(ref _revision);
                    return false;
                }
            }
            await Task.Delay(120, token);
            Volatile.Write(ref _pending, 0);
            return true;
        }

        void Queue(DirectorySnapshot snapshot, int revision, CancellationToken token) {
            Dispatcher.UIThread.Post(() => {
                if (token.IsCancellationRequested || revision != Volatile.Read(ref _revision))
                    return;
                if (snapshot.Error is not null && Current?.Error == snapshot.Error)
                    return;
                _publishedRevision = revision;
                _current = snapshot;
                Changed?.Invoke(this, snapshot);
            });
        }

        public void Dispose() {
            Changed = null;
            _stop.Cancel();
            _stop.Dispose();
        }
    }
}
