using Avalonia.Controls;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Sources.Media;

[Driver("resource-collection", "集合", "媒体")]
public sealed partial class ResourceCollectionDriver : Driver {
    static readonly PropertyType<ResourceCollection?> SourceType = Properties.Collection(MediaFiles.Visual);

    [ModelProperty("集合", Type = nameof(SourceType), Drivable = true)]
    public partial ResourceCollection? Source { get; set; }

    internal static void Register(PluginBuilder builder) => builder.Driver<ResourceCollectionDriver>()
        .Icon(static () => new FluentIcon { Icon = FluentGlyph.Folder, FontSize = 14 })
        .Input(DriverInput.None).Output(ResourceConstraint.CollectionOf(MediaFiles.Visual))
        .Activity(PresentationActivity.Static)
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

[Driver("resource-sequence", "序列播放", "媒体")]
public sealed partial class ResourceSequenceDriver : Driver {
    [ModelProperty("切换间隔（秒）", Min = 1, Max = 86400, Unit = "s", Drivable = true)]
    public partial double Interval { get; set; } = 30;

    [ModelProperty("随机播放", Drivable = true)]
    public partial bool Shuffle { get; set; }

    readonly SequenceControls _controls = new();

    internal static void Register(PluginBuilder builder) {
        ResourceCollectionDriver.Register(builder);
        builder.Driver<ResourceSequenceDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.SlidePlay, FontSize = 14 })
            .Input(ResourceConstraint.CollectionOf(MediaFiles.Visual)).Output(MediaFiles.Visual)
            .Activity(PresentationActivity.Animated)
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
