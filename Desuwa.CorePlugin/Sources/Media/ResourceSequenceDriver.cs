using static Desuwa.CorePlugin.Sources.Media.SequenceControls;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Sources.Media;

public sealed partial class ResourceCollectionDriver : Driver {
    [ObservableProperty] public partial ResourceCollection? Source { get; set; }

    static readonly ModelField<ResourceCollection?> SourceField = new("source", "集合",
        Properties.Collection(MediaFiles.Visual), null, drivable: true);

    internal static void Register(PluginBuilder builder) => builder.Driver<ResourceCollectionDriver>("resource-collection")
        .Catalog("集合", "媒体", static () => new FluentIcon { Icon = FluentGlyph.Folder, FontSize = 14 })
        .Input(DriverInput.None).Output(ResourceConstraint.CollectionOf(MediaFiles.Visual))
        .Activity(PresentationActivity.Static)
        .Field(SourceField, static d => d.Source, static (d, v) => d.Source = v)
        .Inspector("集合", static ui => ui.Field(SourceField, stacked: true))
        .Runtime(static (_, _) => new Runtime());

    sealed class Runtime : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return DriverValue.FromResource(ResourceConstraint.CollectionOf(MediaFiles.Visual), context.Parameter(SourceField));
        }
        public void Dispose() { }
    }
}

public sealed partial class ResourceSequenceDriver : Driver {
    [ObservableProperty] public partial double Interval { get; set; } = 30;
    [ObservableProperty] public partial bool Shuffle { get; set; }

    readonly SequenceControls _controls = new();

    internal static void Register(PluginBuilder builder) {
        ResourceCollectionDriver.Register(builder);
        builder.Driver<ResourceSequenceDriver>("resource-sequence")
            .Catalog("序列播放", "媒体", static () => new FluentIcon { Icon = FluentGlyph.SlidePlay, FontSize = 14 })
            .Input(ResourceConstraint.CollectionOf(MediaFiles.Visual)).Output(MediaFiles.Visual)
            .Activity(PresentationActivity.Animated)
            .Field(IntervalField, static d => d.Interval, static (d, value) => d.Interval = value)
            .Field(ShuffleField, static d => d.Shuffle, static (d, value) => d.Shuffle = value)
            .Inspector("序列播放", static ui => {
                ui.Field(IntervalField);
                ui.Field(ShuffleField);
                ui.Custom(static (model, _) => new Button { Content = "下一项", Command = model._controls.Next });
            })
            .Runtime(static (model, context) => new Runtime(model, context));
    }

    sealed class Runtime(ResourceSequenceDriver model, DriverContext context) : IDriverRuntime {
        readonly SequencePlayback _playback = new(context, model._controls);
        public event Action? Woke { add => _playback.Changed += value; remove => _playback.Changed -= value; }
        public void SetActive(bool active) => _playback.SetActive(active);
        public DriverValue Sample(in DriverSampleContext sample, out bool needsMore) {
            needsMore = false;
            _playback.Configure(sample.Input.AsResource() as ResourceCollection, sample.Input.Constraint!.Member!,
                sample.TargetConstraint ?? MediaFiles.Visual, sample.Parameter(IntervalField), sample.Parameter(ShuffleField));
            return DriverValue.FromResource(MediaFiles.Visual, _playback.Current);
        }
        public void Dispose() => _playback.Dispose();
    }
}
