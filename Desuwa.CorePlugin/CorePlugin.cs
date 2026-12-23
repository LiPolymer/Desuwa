using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Arrangements;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.AudioVisualizer;
using Desuwa.CorePlugin.Elements.Calendar;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Countdown;
using Desuwa.CorePlugin.Elements.Folder;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Note;
using Desuwa.CorePlugin.Elements.NowPlaying;
using Desuwa.CorePlugin.Elements.Pattern;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Elements.Shortcut;
using Desuwa.CorePlugin.Elements.SkiaShader;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.CorePlugin.Elements.SystemStats;
using Desuwa.CorePlugin.Elements.Typography;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Hover;
using Desuwa.CorePlugin.Modifiers.Motion;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Sources.Audio;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.CorePlugin.Sources.Files;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.CorePlugin.Sources.MediaSession;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin;

public sealed class CorePlugin(TimeProvider? timeProvider = null) : IPlugin {
    public string Id => "desuwa.core";

    public void Register(PluginBuilder builder) {
        builder.MigrateScene(CoreSceneMigration.Upgrade);
        AppearanceModifiers.Register(builder);
        TypographyModifier.Register(builder);
        MotionModifiers.Register(builder);
        HoverModifiers.Register(builder);
        builder.Element<ContainerElement>("container")
            .Catalog("容器", "布局", static () => new FluentIcon { Icon = FluentGlyph.Board, FontSize = 16 })
            .View(static (model, context) => new ContainerView(model, context))
            .Preview()
            .Inspector<ContainerInspector>("容器设置")
            .State(write: static (container, data) => {
                if (container.Overflow is { } overflow) {
                    data["overflow"] = overflow switch {
                        ContainerOverflow.Clip => "clip",
                        ContainerOverflow.Scroll => "scroll",
                        ContainerOverflow.Visible => "visible",
                        _ => throw new JsonException("Invalid container overflow.")
                    };
                } else {
                    data.Remove("overflow");
                }
            }, read: static (container, data) => {
                if (data["overflow"] == null) {
                    container.Overflow = null;
                    return;
                }
                container.Overflow = Required<string>(data, "overflow") switch {
                    "clip" => ContainerOverflow.Clip,
                    "scroll" => ContainerOverflow.Scroll,
                    "visible" => ContainerOverflow.Visible,
                    _ => throw new JsonException("Invalid container overflow.")
                };
            });
        Layouts.Register(builder);
        builder.Service(ServiceScope.Application, static () => new FileIcons());
        builder.Service(ServiceScope.Application, static () => new DirectoryWatcher());
        builder.Element<FolderViewElement>("folder-view")
            .Catalog("文件夹视图", "文件", static () => new FluentIcon { Icon = FluentGlyph.Folder, FontSize = 16 },
                creator: static async context => {
                    var path = await FolderInspector.PickFolder(context.Owner);
                    return path is null || context.Lifetime.IsCancellationRequested
                        ? null : new FolderViewElement { Path = path };
                })
            .View<FolderView>()
            .State(FolderViewState.Write, FolderViewState.Read)
            .Inspector<FolderInspector>("文件夹视图设置");
        builder.Service(ServiceScope.Application, () => new ClockService(timeProvider ?? TimeProvider.System));
        builder.Element<ClockElement>("clock")
            .Catalog("时钟", "时间", static () => new FluentIcon { Icon = FluentGlyph.Clock, FontSize = 16 })
            .View<ClockView>()
            .Preview()
            .Field(ClockElement.FormatField, static clock => clock.Format, static (clock, value) => clock.Format = value)
            .State(write: static (clock, data) => {
                ValidateClock(clock.Format, clock.TimeZoneId);
                data[ClockElement.FormatField.Id] = clock.Format;
                data["timeZoneId"] = clock.TimeZoneId;
            }, read: static (clock, data) => {
                var format = Required<string>(data, ClockElement.FormatField.Id);
                var timeZoneId = Required<string>(data, "timeZoneId");
                ValidateClock(format, timeZoneId);
                clock.Format = format;
                clock.TimeZoneId = timeZoneId;
            })
            .Inspector<ClockInspector>("时钟设置");
        builder.Element<NoteElement>("note")
            .Catalog("便签", "文本", static () => new FluentIcon { Icon = FluentGlyph.Note, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<NoteElement?>(NoteElement.CreateDefault()))
            .View<NoteView>()
            .State(NoteState.Write, NoteState.Read)
            .Inspector<NoteInspector>("便签设置");
        builder.Service(static () => new PreviewMedia());
        builder.PreparePreview(PreviewMedia.LoadAsync);
        builder.FileAsset("image", MediaFiles.ImageSlot, PreviewFrame.ImageAsync,
            static source => new ImageElement { Source = source },
            createPreview: static path => new ImageAssetPreview(path));
        builder.FileAsset("video", MediaFiles.VideoSlot, static (path, token) => MediaFiles.ProbeVideoAsync(path, token),
            static source => new VideoElement { Source = source }, isPlayable: true,
            createPreview: static path => new VideoAssetPreview(path));
        builder.FileAsset("album", MediaFiles.AlbumSlot, PreviewFrame.SlideshowAsync,
            static source => new SlideshowElement { Source = source },
            createPreview: static path => new AlbumAssetPreview(path));
        builder.FileScene(MediaFiles.ImageSlot, static (source, name) =>
            Wallpaper(new ImageElement { Source = source, Stretch = Stretch.UniformToFill }, name));
        builder.FileScene(MediaFiles.VideoSlot, static (source, name) =>
            Wallpaper(new VideoElement { Source = source, Stretch = Stretch.UniformToFill, IsMuted = true, IsLooping = true }, name));
        builder.FileScene(MediaFiles.AlbumSlot, static (source, name) =>
            Wallpaper(new SlideshowElement { Source = source, Stretch = Stretch.UniformToFill }, name));
        builder.Service(ServiceScope.Workspace, static () => new VideoSyncGroups());
        builder.Service(static () => new VideoPlaybackService());
        builder.Service(static () => new ImagePlaybackService());
        builder.Diagnostics(static () => new VideoDiagnosticsProbe());
        builder.Diagnostics(static () => new ImageDiagnosticsProbe());
        builder.Element<ImageElement>("image")
            .Catalog("图片 / 动图", "媒体", static () => new FluentIcon { Icon = FluentGlyph.Image, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.ImageSlot, context.Lifetime);
                    return source == null ? null : new ImageElement { Source = source };
                })
            .FileSlot(MediaFiles.ImageSlot, static m => m.Source, static (m, source) => m.Source = source)
            .View<ImageView>()
            .Preview(PreviewMedia.Image)
            .Field(ImageElement.IsPlayingField, static image => image.IsPlaying, static (image, value) => image.IsPlaying = value)
            .Field(ImageElement.PlaybackSpeedField, static image => image.PlaybackSpeed, static (image, value) => image.PlaybackSpeed = value)
            .State(ImageState.Write, ImageState.Read)
            .Inspector<ImageInspector>("图片设置");
        builder.Element<ShortcutElement>("shortcut")
            .Catalog("快捷方式", "文件", static () => new FluentIcon { Icon = FluentGlyph.Link, FontSize = 16 })
            .View<ShortcutView>()
            .State(ShortcutState.Write, ShortcutState.Read)
            .Inspector<ShortcutInspector>("快捷方式设置");
        builder.Element<SlideshowElement>("slideshow")
            .Catalog("幻灯片壁纸", "壁纸", static () => new FluentIcon { Icon = FluentGlyph.SlidePlay, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.AlbumSlot, context.Lifetime);
                    return source == null ? null : new SlideshowElement { Source = source };
                })
            .FileSlot(MediaFiles.AlbumSlot, static m => m.Source, static (m, source) => m.Source = source)
            .View<SlideshowView>()
            .Preview(PreviewMedia.Slideshow)
            .State(SlideshowState.Write, SlideshowState.Read)
            .Inspector<SlideshowInspector>("幻灯片壁纸设置");
        builder.Element<VideoElement>("video")
            .Catalog("视频壁纸", "壁纸", static () => new FluentIcon { Icon = FluentGlyph.Video, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.VideoSlot, context.Lifetime);
                    return source == null ? null : new VideoElement { Source = source };
                })
            .FileSlot(MediaFiles.VideoSlot, static m => m.Source, static (m, source) => m.Source = source)
            .View<VideoView>()
            .Preview(PreviewMedia.Video)
            .State(VideoState.Write, VideoState.Read)
            .Inspector<VideoInspector>("视频壁纸设置");
        builder.Service(ServiceScope.Application, static () => new SystemStatsService());
        builder.Element<SystemStatsElement>("system-stats")
            .Catalog("系统状态", "信息", static () => new FluentIcon { Icon = FluentGlyph.DataLine, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<SystemStatsElement?>(SystemStatsElement.CreateDefault()))
            .View<SystemStatsView>()
            .State(SystemStatsState.Write, SystemStatsState.Read)
            .Inspector<SystemStatsInspector>("系统状态设置");
        builder.Element<ShapeElement>("shape")
            .Catalog("图形", "图形", static () => new FluentIcon { Icon = FluentGlyph.Shapes, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<ShapeElement?>(ShapeElement.CreateDefault()))
            .BrushSlot(static m => m.Fill, static (m, brush) => m.Fill = brush)
            .BrushSlot(static m => m.Stroke, static (m, brush) => m.Stroke = brush)
            .View<ShapeView>()
            .Preview()
            .Gizmo<ShapeGizmo>()
            .Field(ShapeElement.CornerRadiusField, static shape => shape.CornerRadius, static (shape, value) => shape.CornerRadius = value)
            .Field(ShapeElement.StrokeThicknessField, static shape => shape.StrokeThickness, static (shape, value) => shape.StrokeThickness = value)
            .Drive(DriverSlot.Color("fillColor", "填充颜色") with {
                ReadBase = static model => DriverValue.FromColor(model is ShapeElement { Fill: SolidSpec solid } ? solid.Color : Colors.Transparent),
                Active = static model => model is ShapeElement { Fill: SolidSpec }
            })
            .State(ShapeState.Write, ShapeState.Read)
            .Inspector<ShapeInspector>("图形设置");
        builder.Element<PatternElement>("pattern")
            .Catalog("平铺图案", "图形", static () => new FluentIcon { Icon = FluentGlyph.GridDots, FontSize = 16 })
            .View<PatternView>()
            .Preview()
            .Gizmo<PatternGizmo>()
            .State(PatternState.Write, PatternState.Read)
            .Inspector<PatternInspector>("平铺图案设置");
        builder.Element<TypographyElement>("art-text")
            .Catalog("艺术字", "文本", static () => new FluentIcon { Icon = FluentGlyph.DrawText, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<TypographyElement?>(TypographyElement.CreateDefault()))
            .BrushSlot(static m => m.Fill, static (m, brush) => m.Fill = brush)
            .BrushSlot(static m => m.Stroke, static (m, brush) => m.Stroke = brush)
            .View<TypographyView>()
            .Preview()
            .State(TypographyState.Write, TypographyState.Read)
            .Inspector<Elements.Typography.TypographyInspector>("艺术字设置");
        builder.Element<CalendarElement>("calendar")
            .Catalog("日历", "时间", static () => new FluentIcon { Icon = FluentGlyph.CalendarMonth, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<CalendarElement?>(CalendarElement.CreateDefault()))
            .View<CalendarView>()
            .Preview()
            .State(CalendarState.Write, CalendarState.Read)
            .Inspector<CalendarInspector>("日历设置");
        builder.Element<CountdownElement>("countdown")
            .Catalog("倒计时", "时间", static () => new FluentIcon { Icon = FluentGlyph.Timer, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<CountdownElement?>(CountdownElement.CreateDefault()))
            .View<CountdownView>()
            .Preview()
            .State(CountdownState.Write, CountdownState.Read)
            .Inspector<CountdownInspector>("倒计时设置");
        builder.Service(ServiceScope.Application, static () => new AudioCaptureService());
        Sources.ValueOperations.Register(builder);
        Sources.ConversionOperations.Register(builder);
        Sources.SignalOperations.Register(builder);
        AudioDriverSources.Register(builder);
        builder.Element<AudioVisualizerElement>("audio-visualizer")
            .Catalog("音频频谱", "视觉", static () => new FluentIcon { Icon = FluentGlyph.SoundWaveCircle, FontSize = 16 })
            .BrushSlot(static m => m.Fill, static (m, brush) => m.Fill = brush)
            .BrushSlot(static m => m.PeakFill, static (m, brush) => m.PeakFill = brush)
            .View<AudioVisualizerView>()
            .Preview()
            .State(AudioVisualizerState.Write, AudioVisualizerState.Read)
            .Inspector<AudioVisualizerInspector>("音频频谱设置");
        builder.Element<SkiaShaderElement>("skia-shader")
            .Catalog("着色器底纹", "视觉", static () => new FluentIcon { Icon = FluentGlyph.ImageSparkle, FontSize = 16 })
            .View<SkiaShaderView>()
            .Preview()
            .State(SkiaShaderState.Write, SkiaShaderState.Read)
            .Inspector<SkiaShaderInspector>("着色器底纹设置");
        builder.Service(ServiceScope.Application, static () => new MediaSessionService());
        builder.Element<NowPlayingElement>("now-playing")
            .Catalog("正在播放", "信息", static () => new FluentIcon { Icon = FluentGlyph.MusicNote2Play, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<NowPlayingElement?>(NowPlayingElement.CreateDefault()))
            .View<NowPlayingView>()
            .Preview()
            .State(NowPlayingState.Write, NowPlayingState.Read)
            .Inspector<NowPlayingInspector>("正在播放设置");
    }

    static SceneDocument Wallpaper(Element media, string name) {
        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        media.Name = name;
        root.Children.Add(media);
        ((FreeArrangement)root.Arrangement).GetPlacement(media).SetFill();
        return new SceneDocument(root);
    }

    internal static T Required<T>(JsonObject data, string key) =>
        data[key] is JsonValue value && value.TryGetValue<T>(out var result)
            ? result
            : throw new JsonException($"Missing or invalid '{key}'.");

    static void ValidateClock(string format, string timeZoneId) {
        if (ClockElement.FormatTime(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, format) is null)
            throw new JsonException("Invalid clock format.");
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new JsonException("A clock requires a time zone ID.");
    }
}
