using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Arrangements;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Assets;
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
        BrushModel.Register(builder);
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
            .Field(FolderViewElement.AutoArrangeField, static m => m.AutoArrange, static (m, v) => m.AutoArrange = v)
            .Field(FolderViewElement.SnapToGridField, static m => m.SnapToGrid, static (m, v) => m.SnapToGrid = v)
            .Field(FolderViewElement.DescendingField, static m => m.Descending, static (m, v) => m.Descending = v)
            .State(FolderViewState.Write, FolderViewState.Read)
            .Inspector<FolderInspector>("文件夹视图设置");
        builder.Service(ServiceScope.Application, () => new ClockService(timeProvider ?? TimeProvider.System));
        builder.Element<ClockElement>("clock")
            .Catalog("时钟", "时间", static () => new FluentIcon { Icon = FluentGlyph.Clock, FontSize = 16 })
            .View<ClockView>()
            .Preview()
            .Field(ClockElement.FormatField, static clock => clock.Format, static (clock, value) => clock.Format = value)
            .Field(ClockElement.ZoneField, static clock => clock.TimeZoneId, static (clock, value) => clock.TimeZoneId = value)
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
            .Field(NoteElement.TitleField, static m => m.Title, static (m, v) => m.Title = v)
            .Field(NoteElement.TextField, static m => m.Text, static (m, v) => m.Text = v)
            .Field(NoteElement.WrapTextField, static m => m.WrapText, static (m, v) => m.WrapText = v)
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
            .Field(MediaSource(MediaFiles.ImageSlot), static m => m.Source, static (m, v) => m.Source = v)
            .View<ImageView>()
            .Preview(PreviewMedia.Image)
            .Field(ImageElement.IsPlayingField, static image => image.IsPlaying, static (image, value) => image.IsPlaying = value)
            .Field(ImageElement.PlaybackSpeedField, static image => image.PlaybackSpeed, static (image, value) => image.PlaybackSpeed = value)
            .State(ImageState.Write, ImageState.Read)
            .Inspector<ImageInspector>("图片设置");
        builder.Element<ShortcutElement>("shortcut")
            .Catalog("快捷方式", "文件", static () => new FluentIcon { Icon = FluentGlyph.Link, FontSize = 16 })
            .View<ShortcutView>()
            .Field(ShortcutElement.TargetField, static m => m.Target, static (m, v) => m.Target = v)
            .Field(ShortcutElement.LabelField, static m => m.Label, static (m, v) => m.Label = v)
            .State(ShortcutState.Write, ShortcutState.Read)
            .Inspector<ShortcutInspector>("快捷方式设置");
        builder.Element<SlideshowElement>("slideshow")
            .Catalog("幻灯片壁纸", "壁纸", static () => new FluentIcon { Icon = FluentGlyph.SlidePlay, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.AlbumSlot, context.Lifetime);
                    return source == null ? null : new SlideshowElement { Source = source };
                })
            .FileSlot(MediaFiles.AlbumSlot, static m => m.Source, static (m, source) => m.Source = source)
            .Field(MediaSource(MediaFiles.AlbumSlot), static m => m.Source, static (m, v) => m.Source = v)
            .View<SlideshowView>()
            .Preview(PreviewMedia.Slideshow)
            .Field(SlideshowElement.ShuffleField, static m => m.Shuffle, static (m, v) => m.Shuffle = v)
            .State(SlideshowState.Write, SlideshowState.Read)
            .Inspector<SlideshowInspector>("幻灯片壁纸设置");
        builder.Element<VideoElement>("video")
            .Catalog("视频壁纸", "壁纸", static () => new FluentIcon { Icon = FluentGlyph.Video, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.VideoSlot, context.Lifetime);
                    return source == null ? null : new VideoElement { Source = source };
                })
            .FileSlot(MediaFiles.VideoSlot, static m => m.Source, static (m, source) => m.Source = source)
            .Field(MediaSource(MediaFiles.VideoSlot), static m => m.Source, static (m, v) => m.Source = v)
            .View<VideoView>()
            .Preview(PreviewMedia.Video)
            .Field(VideoElement.IsMutedField, static m => m.IsMuted, static (m, v) => m.IsMuted = v)
            .Field(VideoElement.VolumeField, static m => m.Volume, static (m, v) => m.Volume = v)
            .Field(VideoElement.PlaybackSpeedField, static m => m.PlaybackSpeed, static (m, v) => m.PlaybackSpeed = v)
            .Field(VideoElement.IsLoopingField, static m => m.IsLooping, static (m, v) => m.IsLooping = v)
            .Field(VideoElement.DisableAlphaField, static m => m.DisableAlpha, static (m, v) => m.DisableAlpha = v)
            .State(VideoState.Write, VideoState.Read)
            .Inspector<VideoInspector>("视频壁纸设置");
        builder.Service(ServiceScope.Application, static () => new SystemStatsService());
        builder.Element<SystemStatsElement>("system-stats")
            .Catalog("系统状态", "信息", static () => new FluentIcon { Icon = FluentGlyph.DataLine, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<SystemStatsElement?>(SystemStatsElement.CreateDefault()))
            .View<SystemStatsView>()
            .Field(SystemStatsElement.ShowCpuField, static m => m.ShowCpu, static (m, v) => m.ShowCpu = v)
            .Field(SystemStatsElement.ShowMemoryField, static m => m.ShowMemory, static (m, v) => m.ShowMemory = v)
            .Field(SystemStatsElement.ShowBatteryField, static m => m.ShowBattery, static (m, v) => m.ShowBattery = v)
            .Field(SystemStatsElement.ShowBarsField, static m => m.ShowBars, static (m, v) => m.ShowBars = v)
            .Field(SystemStatsElement.HorizontalField, static m => m.Horizontal, static (m, v) => m.Horizontal = v)
            .Inspector("系统状态设置", static ui => {
                ui.Field(SystemStatsElement.ShowCpuField, "显示 CPU 占用");
                ui.Field(SystemStatsElement.ShowMemoryField, "显示内存占用");
                ui.Field(SystemStatsElement.ShowBatteryField, "显示电池电量（若设备有电池）");
                ui.Field(SystemStatsElement.ShowBarsField);
                ui.Field(SystemStatsElement.HorizontalField);
            });
        builder.Element<ShapeElement>("shape")
            .Catalog("图形", "图形", static () => new FluentIcon { Icon = FluentGlyph.Shapes, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<ShapeElement?>(ShapeElement.CreateDefault()))
            .Owned("fill", static m => m.FillModel)
            .Owned("stroke", static m => m.StrokeModel)
            .View<ShapeView>()
            .Preview()
            .Gizmo<ShapeGizmo>()
            .Field(ShapeElement.CornerRadiusField, static shape => shape.CornerRadius, static (shape, value) => shape.CornerRadius = value)
            .Field(ShapeElement.StrokeThicknessField, static shape => shape.StrokeThickness, static (shape, value) => shape.StrokeThickness = value)
            .State(ShapeState.Write, ShapeState.Read)
            .Inspector<ShapeInspector>("图形设置");
        builder.Element<PatternElement>("pattern")
            .Catalog("平铺图案", "图形", static () => new FluentIcon { Icon = FluentGlyph.GridDots, FontSize = 16 })
            .View<PatternView>()
            .Preview()
            .Gizmo<PatternGizmo>()
            .Field(PatternElement.PitchField, static m => m.Pitch, static (m, v) => m.Pitch = v)
            .Field(PatternElement.WeightPercentField, static m => m.WeightPercent, static (m, v) => m.WeightPercent = v)
            .Field(PatternElement.MotifAngleField, static m => m.MotifAngle, static (m, v) => m.MotifAngle = v)
            .Field(PatternElement.ColorField, static m => m.Color, static (m, v) => m.Color = v)
            .State(PatternState.Write, PatternState.Read)
            .Inspector<PatternInspector>("平铺图案设置");
        builder.Element<TypographyElement>("art-text")
            .Catalog("艺术字", "文本", static () => new FluentIcon { Icon = FluentGlyph.DrawText, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<TypographyElement?>(TypographyElement.CreateDefault()))
            .Owned("fill", static m => m.FillModel)
            .Owned("stroke", static m => m.StrokeModel)
            .View<TypographyView>()
            .Preview()
            .State(TypographyState.Write, TypographyState.Read)
            .Inspector<Elements.Typography.TypographyInspector>("艺术字设置");
        builder.Element<CalendarElement>("calendar")
            .Catalog("日历", "时间", static () => new FluentIcon { Icon = FluentGlyph.CalendarMonth, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<CalendarElement?>(CalendarElement.CreateDefault()))
            .View<CalendarView>()
            .Preview()
            .Field(CalendarElement.ShowHeaderField, static m => m.ShowHeader, static (m, v) => m.ShowHeader = v)
            .Field(CalendarElement.ShowWeekdayNamesField, static m => m.ShowWeekdayNames, static (m, v) => m.ShowWeekdayNames = v)
            .Field(CalendarElement.ShowAdjacentMonthDaysField, static m => m.ShowAdjacentMonthDays, static (m, v) => m.ShowAdjacentMonthDays = v,
                visible: static m => m.Layout == CalendarLayout.MonthGrid)
            .Field(CalendarElement.ShowLunarField, static m => m.ShowLunar, static (m, v) => m.ShowLunar = v)
            .Field(CalendarElement.HighlightWeekendsField, static m => m.HighlightWeekends, static (m, v) => m.HighlightWeekends = v)
            .Field(CalendarElement.AccentColorField, static m => m.AccentColor, static (m, v) => m.AccentColor = v)
            .State(CalendarState.Write, CalendarState.Read)
            .Inspector<CalendarInspector>("日历设置");
        builder.Element<CountdownElement>("countdown")
            .Catalog("倒计时", "时间", static () => new FluentIcon { Icon = FluentGlyph.Timer, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<CountdownElement?>(CountdownElement.CreateDefault()))
            .View<CountdownView>()
            .Preview()
            .Field(CountdownElement.TitleField, static m => m.Title, static (m, v) => m.Title = v)
            .Field(CountdownElement.RepeatAnnuallyField, static m => m.RepeatAnnually, static (m, v) => m.RepeatAnnually = v,
                visible: static m => m.Mode == CountdownMode.TargetDate)
            .Field(CountdownElement.ShowSecondsField, static m => m.ShowSeconds, static (m, v) => m.ShowSeconds = v,
                visible: static m => m.Mode is CountdownMode.TargetDate or CountdownMode.DailyTime || !m.ShowPercent)
            .Field(CountdownElement.ShowPercentField, static m => m.ShowPercent, static (m, v) => m.ShowPercent = v)
            .Field(CountdownElement.AccentColorField, static m => m.AccentColor, static (m, v) => m.AccentColor = v)
            .Field(CountdownElement.StrokeThicknessField, static m => m.StrokeThickness, static (m, v) => m.StrokeThickness = v)
            .State(CountdownState.Write, CountdownState.Read)
            .Inspector<CountdownInspector>("倒计时设置");
        builder.Service(ServiceScope.Application, static () => new AudioCaptureService());
        Sources.ValueOperations.Register(builder);
        Sources.ConversionOperations.Register(builder);
        Sources.SignalOperations.Register(builder);
        AudioDriverSources.Register(builder);
        builder.Element<AudioVisualizerElement>("audio-visualizer")
            .Catalog("音频频谱", "视觉", static () => new FluentIcon { Icon = FluentGlyph.SoundWaveCircle, FontSize = 16 })
            .Owned("fill", static m => m.FillModel)
            .Owned("peakFill", static m => m.PeakFillModel)
            .View<AudioVisualizerView>()
            .Preview()
            .State(AudioVisualizerState.Write, AudioVisualizerState.Read)
            .Inspector<AudioVisualizerInspector>("音频频谱设置");
        builder.Element<SkiaShaderElement>("skia-shader")
            .Catalog("着色器底纹", "视觉", static () => new FluentIcon { Icon = FluentGlyph.ImageSparkle, FontSize = 16 })
            .View<SkiaShaderView>()
            .Preview()
            .Field(SkiaShaderElement.Color1Field, static m => m.Color1, static (m, v) => m.Color1 = v)
            .Field(SkiaShaderElement.Color2Field, static m => m.Color2, static (m, v) => m.Color2 = v)
            .Field(SkiaShaderElement.Color3Field, static m => m.Color3, static (m, v) => m.Color3 = v)
            .Field(SkiaShaderElement.Color4Field, static m => m.Color4, static (m, v) => m.Color4 = v)
            .Field(SkiaShaderElement.SpeedField, static m => m.Speed, static (m, v) => m.Speed = v)
            .Field(SkiaShaderElement.ScaleField, static m => m.Scale, static (m, v) => m.Scale = v)
            .Field(SkiaShaderElement.IntensityField, static m => m.Intensity, static (m, v) => m.Intensity = v)
            .Field(SkiaShaderElement.ComplexityField, static m => m.Complexity, static (m, v) => m.Complexity = v)
            .Field(SkiaShaderElement.IsPlayingField, static m => m.IsPlaying, static (m, v) => m.IsPlaying = v)
            .Field(SkiaShaderElement.PointerReactiveField, static m => m.PointerReactive, static (m, v) => m.PointerReactive = v)
            .Field(SkiaShaderElement.CustomSkslField, static m => m.CustomSksl, static (m, v) => m.CustomSksl = v)
            .State(SkiaShaderState.Write, SkiaShaderState.Read)
            .Inspector<SkiaShaderInspector>("着色器底纹设置");
        builder.Service(ServiceScope.Application, static () => new MediaSessionService());
        builder.Element<NowPlayingElement>("now-playing")
            .Catalog("正在播放", "信息", static () => new FluentIcon { Icon = FluentGlyph.MusicNote2Play, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<NowPlayingElement?>(NowPlayingElement.CreateDefault()))
            .View<NowPlayingView>()
            .Preview()
            .Field(NowPlayingElement.ShowCoverField, static m => m.ShowCover, static (m, v) => m.ShowCover = v)
            .Field(NowPlayingElement.ShowArtistField, static m => m.ShowArtist, static (m, v) => m.ShowArtist = v)
            .Field(NowPlayingElement.ShowAlbumField, static m => m.ShowAlbum, static (m, v) => m.ShowAlbum = v,
                visible: static m => m.Layout != NowPlayingLayout.Compact)
            .Field(NowPlayingElement.ShowProgressField, static m => m.ShowProgress, static (m, v) => m.ShowProgress = v)
            .Field(NowPlayingElement.ShowStatusBadgeField, static m => m.ShowStatusBadge, static (m, v) => m.ShowStatusBadge = v)
            .Field(NowPlayingElement.HideWhenIdleField, static m => m.HideWhenIdle, static (m, v) => m.HideWhenIdle = v)
            .Field(NowPlayingElement.UseCoverAccentField, static m => m.UseCoverAccent, static (m, v) => m.UseCoverAccent = v)
            .Field(NowPlayingElement.CoverCornerRadiusField, static m => m.CoverCornerRadius, static (m, v) => m.CoverCornerRadius = v,
                visible: static m => m.ShowCover && m.Layout != NowPlayingLayout.Vinyl)
            .State(NowPlayingState.Write, NowPlayingState.Read)
            .Inspector("正在播放设置", static ui => {
                ui.Custom(NowPlayingInspector.EditLayout);
                ui.Field(NowPlayingElement.ShowCoverField);
                ui.Field(NowPlayingElement.CoverCornerRadiusField, "封面圆角（DIP）");
                ui.Field(NowPlayingElement.ShowArtistField, "显示艺人");
                ui.Field(NowPlayingElement.ShowAlbumField);
                ui.Field(NowPlayingElement.ShowProgressField);
                ui.Field(NowPlayingElement.ShowStatusBadgeField);
                ui.Field(NowPlayingElement.UseCoverAccentField, "封面主题色");
                ui.Field(NowPlayingElement.HideWhenIdleField, "空闲时隐藏");
            });
    }

    static ModelField<FileReference?> MediaSource(FileSlotType slot) => new("source", slot.Name, null,
        new PropertyCodec<FileReference?>(static source => {
            var data = new JsonObject();
            FileReference.Write(data, source);
            return data;
        }, static data => FileReference.Read(data), (initial, commit, services) => {
            var picker = new FilePicker();
            if (services != null) picker.Bind(services, slot, CancellationToken.None);
            picker.Value = initial;
            picker.ValueChanged += commit;
            return (picker, value => picker.Value = value);
        }), transient: true, showInInspector: false);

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
