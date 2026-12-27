using System.Collections.Immutable;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Sources.Media;

// Commands belong to the editable model; each mounted consumer owns its own cursor and clock.
internal sealed class SequenceControls {
    internal static readonly ModelField<double> IntervalField = new("interval", "切换间隔（秒）",
        Properties.Number.WithRange(1, 86400).WithUnit("s"), 30, drivable: true);
    internal static readonly ModelField<bool> ShuffleField = new("shuffle", "随机播放", Properties.Boolean, false, drivable: true);
    event Action? Advance;
    RelayCommand? _next;
    internal RelayCommand Next => _next ??= new(() => Advance?.Invoke(), () => Advance != null);

    internal void Enable(Action action, bool enabled) {
        if (enabled) Advance += action;
        else Advance -= action;
        _next?.NotifyCanExecuteChanged();
    }
}

internal sealed class SequencePlayback(IRuntimeContext context, SequenceControls controls) : IDisposable {
    ResourceCollection? _source;
    ResourceConstraint? _member, _target, _rule;
    ImmutableArray<FileReference> _items = [];
    int _index = -1;
    bool _active, _playing, _shuffle, _enabled, _loaded;
    int _pendingSkips;
    CancellationTokenSource? _request;
    SceneWakeup? _alarm;
    TimeSpan _start, _interval, _pausedAt;
    internal event Action? Changed;
    internal FileReference? Current => _index < 0 ? null : _items[_index];
    internal bool Loading => _request != null;

    internal void SetActive(bool active) {
        if (_active == active) return;
        _active = active;
        if (!active) {
            if (_playing) _pausedAt = context.Clock.Elapsed;
            CancelRefresh();
        } else {
            if (_playing) _start += context.Clock.Elapsed - _pausedAt;
            if (!_loaded) Refresh();
            else Schedule();
        }
        UpdateEnabled();
    }

    internal void Configure(ResourceCollection? source, ResourceConstraint member, ResourceConstraint target,
        double seconds, bool shuffle, bool playing = true) {
        _shuffle = shuffle;
        var interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 86400));
        bool reschedule = _interval != interval || _playing != playing;
        _interval = interval;
        if (_playing != playing) {
            if (playing && _active) _start += context.Clock.Elapsed - _pausedAt;
            else _pausedAt = context.Clock.Elapsed;
            _playing = playing;
        }
        if (_source == source && _target == target && _member == member) {
            if (reschedule) Schedule();
            return;
        }
        CancelRefresh();
        _target = target;
        _member = member;
        _rule = target == member || target == MediaFiles.Visual ? member
            : member == MediaFiles.Visual ? target : member.And(target);
        _source = source;
        _loaded = false;
        _index = -1;
        _items = [];
        if (_active) Refresh();
        UpdateEnabled();
    }

    void UpdateEnabled() {
        bool enabled = _active && _source != null && (_source is not ResourceCollection.Snapshot || _items.Length > 1);
        if (_enabled == enabled) return;
        _enabled = enabled;
        controls.Enable(Skip, enabled);
    }

    void CancelRefresh() {
        _alarm?.Cancel();
        _pendingSkips = 0;
        _request?.Cancel();
        _request = null;
    }

    void Skip() {
        if (_request != null) {
            _pendingSkips++;
            return;
        }
        _alarm?.Cancel();
        Refresh();
    }

    void Schedule() {
        if (!_active || !_playing || _request != null || _source == null || (_source is ResourceCollection.Snapshot && _items.Length <= 1)) {
            _alarm?.Cancel();
            return;
        }
        _alarm ??= context.Clock.CreateWakeup(Refresh);
        _alarm.Schedule(_start + _interval - context.Clock.Elapsed);
    }

    async void Refresh() {
        if (_source == null || _request != null) return;
        var old = Current;
        bool notify = _loaded;
        if (!_loaded || _source is not ResourceCollection.Snapshot) {
            using var request = _request = new CancellationTokenSource();
            try {
                var scan = _source.ResolveAsync(_rule!, context.Services, request.Token);
                notify |= !scan.IsCompleted;
                var items = await scan;
                if (request.IsCancellationRequested) return;
                _items = items;
            } catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) {
                if (request.IsCancellationRequested) return;
                _items = [];
            }
            _request = null;
            UpdateEnabled();
        }
        _loaded = true;
        _index = Sequence.Next(_items, old, _index, _shuffle);
        while (_pendingSkips > 0 && _index >= 0) {
            _index = Sequence.Next(_items, Current, _index, _shuffle);
            _pendingSkips--;
        }
        _pendingSkips = 0;
        _start = context.Clock.Elapsed;
        if (!_playing) _pausedAt = _start;
        Schedule();
        if (notify && (old == null || old != Current)) Changed?.Invoke();
    }

    public void Dispose() {
        SetActive(false);
        _alarm?.Dispose();
    }
}

internal static class Sequence {
    // Retain the occurrence, not just the reference: A, A, B must reach B.
    internal static int Next(ImmutableArray<FileReference> items, FileReference? previous, int index, bool shuffle) {
        if (items.IsEmpty) return -1;
        if (index < 0 || index >= items.Length || items[index] != previous)
            index = previous == null ? -1 : items.IndexOf(previous);
        if (!shuffle || items.Length == 1) return (index + 1) % items.Length;
        int candidate = Random.Shared.Next(index < 0 ? items.Length : items.Length - 1);
        return index >= 0 && candidate >= index ? candidate + 1 : candidate;
    }
}
