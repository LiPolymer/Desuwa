using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Sources.Media;

public sealed partial class ResourceSequenceDriver : Driver {
    [ObservableProperty] public partial ResourceCollection? Source { get; set; }
    [ObservableProperty] public partial double Interval { get; set; } = 30;
    [ObservableProperty] public partial bool Shuffle { get; set; }

    static readonly ModelField<ResourceCollection?> SourceField = new("source", "资源集合", Properties.Collection(MediaFiles.Visual), null);
    static readonly ModelField<double> IntervalField = new("interval", "切换间隔（秒）",
        Properties.Number.WithRange(1, 86400).WithUnit("s"), 30, drivable: true);
    static readonly ModelField<bool> ShuffleField = new("shuffle", "随机播放", Properties.Boolean, false, drivable: true);

    internal static void Register(PluginBuilder builder) => builder.Driver<ResourceSequenceDriver>("resource-sequence")
        .Catalog("资源序列", "媒体", static () => new FluentIcon { Icon = FluentGlyph.SlidePlay, FontSize = 14 })
        .Input(DriverValueKind.Resource).Output(MediaFiles.Visual)
        .Activity(PresentationActivity.Animated)
        .Field(SourceField, static d => d.Source, static (d, value) => d.Source = value)
        .Field(IntervalField, static d => d.Interval, static (d, value) => d.Interval = value)
        .Field(ShuffleField, static d => d.Shuffle, static (d, value) => d.Shuffle = value)
        .Runtime(static (model, context) => new Runtime(model, context));

    sealed class Runtime(ResourceSequenceDriver model, DriverContext context) : IDriverRuntime {
        ResourceCollection? _source;
        ResourceConstraint? _target;
        ImmutableArray<FileReference> _items = [];
        int _index = -1;
        bool _shuffle;
        CancellationTokenSource? _request;
        SceneWakeup? _alarm;
        TimeSpan _start, _interval, _pausedAt;
        public event Action? Woke;

        public void SetActive(bool active) {
            if (active) {
                _start += context.Clock.Elapsed - _pausedAt;
                if (_source != null && _index < 0) Refresh();
                else Schedule();
            } else {
                _pausedAt = context.Clock.Elapsed;
                _alarm?.Cancel();
                _request?.Cancel();
                _request = null;
            }
        }

        public DriverValue Sample(in DriverSampleContext sample, out bool needsMore) {
            needsMore = false;
            _shuffle = sample.Parameter(ShuffleField);
            var interval = TimeSpan.FromSeconds(Math.Clamp(sample.Parameter(IntervalField), 1, 86400));
            var target = sample.Input.Constraint ?? MediaFiles.Visual;
            if (_source != model.Source || target != _target) {
                _request?.Cancel();
                _request = null;
                _alarm?.Cancel();
                _target = target;
                _source = model.Source;
                _index = -1;
                _items = [];
                _interval = interval;
                if (_source != null) Refresh();
            } else if (_interval != interval) {
                _interval = interval;
                Schedule();
            }
            return _index < 0 ? sample.Input : DriverValue.FromResource(MediaFiles.Visual, _items[_index]);
        }

        void Schedule() {
            if (_request != null || _source == null || (_source is ResourceCollection.Snapshot && _items.Length <= 1)) return;
            _alarm ??= context.Clock.CreateWakeup(Refresh);
            _alarm.Schedule(_start + _interval - context.Clock.Elapsed);
        }

        async void Refresh() {
            if (_source == null || _request != null) return;
            var old = _index >= 0 ? _items[_index] : null;
            if (_index < 0 || _source is not ResourceCollection.Snapshot) {
                using var request = _request = new CancellationTokenSource();
                try {
                    var rule = _target == MediaFiles.Image || _target == MediaFiles.Video || _target == MediaFiles.Visual
                        ? _target : MediaFiles.Visual.And(_target!);
                    var items = await _source.ResolveAsync(rule!, context.Services, request.Token);
                    if (request.IsCancellationRequested) return;
                    _items = items;
                    _request = null;
                } catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
            }
            _index = Sequence.Next(_items, old, _index, _shuffle);
            _start = context.Clock.Elapsed;
            Schedule();
            if (old != (_index >= 0 ? _items[_index] : null)) Woke?.Invoke();
        }

        public void Dispose() {
            _request?.Cancel();
            _alarm?.Dispose();
        }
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
