using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Arrangements;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Assets;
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
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.Note;
using Desuwa.CorePlugin.Elements.NowPlaying;
using Desuwa.CorePlugin.Elements.Pattern;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Elements.Shortcut;
using Desuwa.CorePlugin.Elements.SkiaShader;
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
using Desuwa.Framework.Prefabs;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin;

public sealed class CorePlugin(TimeProvider? timeProvider = null) : IPlugin {
    public string Id => "desuwa.core";

    public void Register(PluginBuilder builder) {
        builder.ElementPrefab("floating-clock", "悬浮时钟", static _ => FloatingClock(), "带柔和投影和指针视差的时钟")
            .Catalog("时间", static () => new FluentIcon { Icon = FluentGlyph.Clock, FontSize = 16 });
        builder.ModifierPrefab("soft-lift", "柔光悬浮", static _ => {
            var shadow = new ShadowModifier { BlurRadius = 24, OffsetY = 6, Color = Color.FromArgb(120, 16, 20, 48) };
            var motion = new ParallaxModifier { StrengthX = 8, StrengthY = 5, Smoothness = .16 };
            return new ModifierPrefabContent([shadow, motion], [
                new(new Guid("37398c7b-e13a-48a3-abf6-44f70233281d"), "柔化半径", "", $"modifier:{shadow.Id:D}/field:{ShadowModifier.BlurRadiusField.Id}"),
                new(new Guid("6a013a78-fe65-4588-94bf-98cec6899ab2"), "阴影颜色", "", $"modifier:{shadow.Id:D}/field:{ShadowModifier.ColorField.Id}")
            ]);
        }, "柔和的投影和跟随指针的轻微视差")
            .Catalog("动效", static () => new FluentIcon { Icon = FluentGlyph.Layer, FontSize = 16 });
        BrushModel.Register(builder);
        AppearanceModifiers.Register(builder);
        TypographyModifier.Register(builder);
        MotionModifiers.Register(builder);
        HoverModifiers.Register(builder);
        builder.Element<ContainerElement>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Board, FontSize = 16 })
            .View(static (model, context) => new ContainerView(model, context))
            .Preview()
            .Inspector("容器设置", static ui => {
                ui.Field(ContainerElement.OverflowField);
                ui.CustomMulti(static (_, _) => new Avalonia.Controls.TextBlock {
                    Text = "裁剪适合壁纸根容器与卡片；自动滚动支持内容超出时滚动；允许溢出可完整显示外发光与阴影。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
            });
        Layouts.Register(builder);
        builder.Service(ServiceScope.Application, static () => new FileIcons());
        builder.Service(ServiceScope.Application, static () => new DirectoryWatcher());
        builder.Element<FolderViewElement, FolderView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Folder, FontSize = 16 })
            .Creator(static async context => {
                var path = await FolderInspector.PickFolder(context.Owner);
                return path is null || context.Lifetime.IsCancellationRequested
                    ? null : new FolderViewElement { Path = path };
            })
            .Field(FolderViewElement.PathField, static m => m.Path, static (m, v) => m.Path = v)
            .Field(FolderViewElement.ModeField.WithEditor(static (binding, ctx) => FolderInspector.BuildModeGrid(binding, ctx.Lifetime)), static m => m.Mode, static (m, v) => m.Mode = v)
            .Field(FolderViewElement.IconSizeField, static m => m.IconSize, static (m, v) => m.IconSize = v,
                visible: static m => m.Mode == FolderViewMode.Desktop)
            .Field(FolderViewElement.AutoArrangeField, static m => m.AutoArrange, static (m, v) => m.AutoArrange = v,
                visible: static m => m.Mode == FolderViewMode.Desktop)
            .Field(FolderViewElement.SnapToGridField, static m => m.SnapToGrid, static (m, v) => m.SnapToGrid = v,
                visible: static m => m.Mode == FolderViewMode.Desktop)
            .Field(FolderViewElement.SortField, static m => m.Sort, static (m, v) => m.Sort = v)
            .Field(FolderViewElement.DescendingField, static m => m.Descending, static (m, v) => m.Descending = v,
                visible: static m => m.Sort != FolderSort.Manual)
            .Field(FolderViewElement.OrderField, static m => m.Order, static (m, v) => m.Order = v)
            .Field(FolderViewElement.PositionsField, static m => m.Positions, static (m, v) => m.Positions = v)
            .Field(FolderViewElement.ColumnWidthsField, static m => m.ColumnWidths, static (m, v) => m.ColumnWidths = v)
            .Inspector("文件夹视图设置", static ui => {
                ui.Custom(static (target, context) => FolderInspector.BuildPathRow(target, context.Lifetime));
                ui.Field(FolderViewElement.ModeField, stacked: true);
                ui.Row(static r => {
                    r.Field(FolderViewElement.SortField);
                    r.Field(FolderViewElement.DescendingField, "降序");
                });
                ui.Field(FolderViewElement.IconSizeField);
                ui.Field(FolderViewElement.AutoArrangeField);
                ui.Field(FolderViewElement.SnapToGridField);
                ui.Custom(static (target, context) => FolderInspector.BuildDesktopActions(target, context.Lifetime));
            });
        builder.Service(ServiceScope.Application, () => new ClockService(timeProvider ?? TimeProvider.System));
        builder.Element<ClockElement, ClockView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Clock, FontSize = 16 })
            .Preview()
            .Inspector("时钟设置", static ui => {
                ui.Field(ClockElement.FormatField);
                ui.Custom(static (target, context) => ClockInspector.BuildFormatPreview(target, context));
                ui.Field(ClockElement.TimeZoneIdField);
            });
        builder.Element<NoteElement, NoteView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Note, FontSize = 16 })
            .Creator(static _ => ValueTask.FromResult<NoteElement?>(NoteElement.CreateDefault()))
            .Inspector("便签设置", static ui => {
                ui.Field(NoteElement.TitleField);
                ui.Field(NoteElement.TextField);
                ui.Row(static r => {
                    r.Field(NoteElement.TextAlignmentField);
                    r.Field(NoteElement.LineHeightField);
                });
                ui.Field(NoteElement.WrapTextField);
            });
        builder.Service(static () => new PreviewMedia());
        builder.PreparePreview(PreviewMedia.LoadAsync);
        builder.ResourceConstraint(MediaFiles.Image);
        builder.ResourceConstraint(MediaFiles.Video);
        builder.ResourceConstraint(MediaFiles.Visual);
        builder.ResourceConstraint(MediaFiles.Media);
        builder.ResourceConstraint(ResourceConstraint.CollectionOf(MediaFiles.Image));
        builder.ResourceConstraint(ResourceConstraint.CollectionOf(MediaFiles.Video));
        builder.ResourceConstraint(ResourceConstraint.CollectionOf(MediaFiles.Visual));
        builder.FileAsset("image", MediaFiles.ImageSlot, PreviewFrame.ImageAsync,
            MediaElement.FromSource,
            createPreview: static path => new ImageAssetPreview(path));
        builder.FileAsset("video", MediaFiles.VideoSlot, static (path, token) => MediaFiles.ProbeVideoAsync(path, token),
            MediaElement.FromSource, isPlayable: true,
            createPreview: static path => new VideoAssetPreview(path));
        builder.FileScene(MediaFiles.ImageSlot, static (source, name) =>
            Wallpaper(new MediaElement { Source = source, Stretch = Stretch.UniformToFill, InterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.None }, name));
        builder.FileScene(MediaFiles.VideoSlot, static (source, name) =>
            Wallpaper(MediaElement.FromSource(source), name));
        var slideshowId = builder.ElementPrefab("slideshow", "幻灯片壁纸", Slideshow)
            .Catalog("壁纸", static () => new FluentIcon { Icon = FluentGlyph.SlidePlay, FontSize = 16 },
                static async (context, instance) => {
                    var source = await CollectionPicker.PickAsync(context.Owner, context.Services, MediaFiles.Image, context.Lifetime);
                    if (source == null) return false;
                    SetSlideshowSource(instance, source);
                    return true;
                }).Id;
        builder.CollectionScene(MediaFiles.Image, (source, name) => {
            var instance = new PrefabElement { PrefabId = slideshowId };
            SetSlideshowSource(instance, source);
            return Wallpaper(instance, name);
        });
        builder.Service(ServiceScope.Workspace, static () => new VideoSyncGroups());
        builder.Service(static () => new VideoPlaybackService());
        builder.Service<IImageResourceService>(static services => new ImageResourceService(services));
        builder.Service(static () => new ImagePlaybackService());
        builder.Diagnostics(static () => new VideoDiagnosticsProbe());
        builder.Diagnostics(static () => new ImageDiagnosticsProbe());
        MediaTransition.Register(builder);
        builder.Element<MediaElement, MediaView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Video, FontSize = 16 })
            .Creator(static async context => {
                var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.Media.Files, context.Lifetime);
                return source == null ? null : MediaElement.FromSource(source);
            })
            .Preview(PreviewMedia.Media)
            .Field(SequenceControls.IntervalField, static m => m.Interval, static (m, v) => m.Interval = v,
                visible: static m => m.CanSequence)
            .Field(SequenceControls.ShuffleField, static m => m.Shuffle, static (m, v) => m.Shuffle = v,
                visible: static m => m.CanSequence)
            .Field(MediaElement.VolumeField, static m => m.Volume, static (m, v) => m.Volume = v,
                visible: static m => m.CanAudio && (!m.IsMuted || m.Drivers.Get("isMuted").Count != 0))
            .Inspector("媒体设置", static ui => {
                ui.Field(MediaElement.SourceField);
                ui.Field(SequenceControls.IntervalField);
                ui.Field(SequenceControls.ShuffleField);
                ui.Custom(MediaInspector.BuildNext);
                ui.Custom(static (target, context) => MediaInspector.BuildStatus(target, context.Lifetime));
                ui.Row(static r => {
                    r.Field(MediaElement.StretchField);
                    r.Field(MediaElement.InterpolationModeField);
                });
                ui.Row(static r => {
                    r.Field(MediaElement.AlignmentXField);
                    r.Field(MediaElement.AlignmentYField);
                });
                ui.Row(static r => {
                    r.Field(MediaElement.IsPlayingField);
                    r.Field(MediaElement.IsLoopingField);
                });
                ui.Field(MediaElement.PlaybackSpeedField);
                ui.Field(MediaElement.IsMutedField);
                ui.Field(MediaElement.VolumeField);
                ui.Field(MediaElement.DisableAlphaField);
                ui.Custom(MediaInspector.BuildSyncGroupEditor);
                ui.Owned(static m => m.Transition);
            });
        builder.Element<ShortcutElement, ShortcutView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Link, FontSize = 16 })
            .Inspector("快捷方式设置", static ui => {
                ui.Field(ShortcutElement.TargetField);
                ui.Custom(static (target, context) => ShortcutInspector.BuildPickButtons(target, context.Lifetime));
                ui.Field(ShortcutElement.LabelField);
                ui.Row(static r => {
                    r.Field(ShortcutElement.IconSizeField);
                    r.Field(ShortcutElement.LayoutField);
                });
            });
        builder.Service(ServiceScope.Application, static () => new SystemStatsService());
        builder.Element<SystemStatsElement, SystemStatsView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.DataLine, FontSize = 16 })
            .Creator(static _ => ValueTask.FromResult<SystemStatsElement?>(SystemStatsElement.CreateDefault()))
            .Inspector("系统状态设置", static ui => {
                ui.Field(SystemStatsElement.ShowCpuField, "显示 CPU 占用");
                ui.Field(SystemStatsElement.ShowMemoryField, "显示内存占用");
                ui.Field(SystemStatsElement.ShowBatteryField, "显示电池电量（若设备有电池）");
                ui.Field(SystemStatsElement.ShowBarsField);
                ui.Field(SystemStatsElement.HorizontalField);
            });
        builder.Element<ShapeElement, ShapeView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Shapes, FontSize = 16 })
            .Creator(static _ => ValueTask.FromResult<ShapeElement?>(ShapeElement.CreateDefault()))
            .Preview()
            .Gizmo<ShapeGizmo>()
            .Inspector("图形设置", static ui => {
                ui.Field(ShapeElement.KindField);
                ui.Custom(ShapeInspectorHelpers.CreateGizmoHint);
                ui.Row(static r => {
                    r.Owned(static m => m.FillModel, "填充");
                    r.Owned(static m => m.StrokeModel, "描边");
                });
                ui.Field(ShapeElement.StrokeThicknessField, "描边宽度（DIP）");
                ui.Field(ShapeElement.DashedField);
                ui.Row(static r => {
                    r.Field(ShapeElement.DashLengthField, "长度");
                    r.Field(ShapeElement.DashGapField, "间隔");
                });
                ui.Field(ShapeElement.CornerRadiusField, "圆角（DIP）");
                ui.Field(ShapeElement.SidesField);
                ui.Field(ShapeElement.InnerRadiusRatioField);
                ui.Row(static r => {
                    r.Field(ShapeElement.StartAngleField, "起始角°");
                    r.Field(ShapeElement.SweepAngleField, "扫掠角°");
                });
                ui.Field(ShapeElement.LineAngleField, "角度（°）");
                ui.Custom(ShapeInspectorHelpers.CreatePathDataEditor);
                ui.Field(ShapeElement.PathStretchField);
            });
        builder.Element<PatternElement, PatternView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.GridDots, FontSize = 16 })
            .Preview()
            .Gizmo<PatternGizmo>()
            .Inspector("平铺图案设置", static ui => {
                ui.Row(static r => {
                    r.Field(PatternElement.KindField);
                    r.Field(PatternElement.ColorField);
                });
                ui.Field(PatternElement.PitchField, "间距（DIP）");
                ui.Field(PatternElement.WeightPercentField, "粗细（间距的 %）");
                ui.Field(PatternElement.MotifAngleField, "单元角度（°）");
                ui.Custom(static (_, _) => new Avalonia.Controls.TextBlock {
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap,
                    Text = "水平拖动画布内的圆点调间距，按 Shift 每 4 DIP 吸附。搭配「渐隐蒙版」可让纹理在边缘消失。"
                });
            });
        builder.Element<TypographyElement, TypographyView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.DrawText, FontSize = 16 })
            .Creator(static _ => ValueTask.FromResult<TypographyElement?>(TypographyElement.CreateDefault()))
            .Preview()
            .Inspector("艺术字设置", static ui => {
                ui.Field(TypographyElement.TextField);
                ui.Field(TypographyElement.TextAlignmentField);
                ui.Row(static r => {
                    r.Field(TypographyElement.LetterSpacingField, "字距（DIP）");
                    r.Field(TypographyElement.LineHeightField, "行距（0=自动）");
                });
                ui.Row(static r => {
                    r.Field(TypographyElement.VerticalField);
                    r.Field(TypographyElement.UppercaseField);
                });
                ui.Field(TypographyElement.WrapTextField);
                ui.Row(static r => {
                    r.Owned(static m => m.FillModel, "填充覆盖");
                    r.Owned(static m => m.StrokeModel, "描边");
                });
                ui.Field(TypographyElement.StrokeThicknessField, "描边宽度（DIP）");
            });
        builder.Element<CalendarElement, CalendarView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.CalendarMonth, FontSize = 16 })
            .Creator(static _ => ValueTask.FromResult<CalendarElement?>(CalendarElement.CreateDefault()))
            .Preview()
            .Inspector("日历设置", static ui => {
                ui.Field(CalendarElement.LayoutField);
                ui.Field(CalendarElement.FirstDayOfWeekField);
                ui.Field(CalendarElement.ShowHeaderField);
                ui.Field(CalendarElement.ShowWeekdayNamesField);
                ui.Field(CalendarElement.ShowAdjacentMonthDaysField);
                ui.Field(CalendarElement.ShowLunarField);
                ui.Field(CalendarElement.HighlightWeekendsField);
                ui.Field(CalendarElement.AccentColorField);
                ui.Field(CalendarElement.TimeZoneIdField);
            });
        builder.Element<CountdownElement, CountdownView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Timer, FontSize = 16 })
            .Creator(static _ => ValueTask.FromResult<CountdownElement?>(CountdownElement.CreateDefault()))
            .Preview()
            .Inspector("倒计时设置", static ui => {
                ui.Field(CountdownElement.TitleField);
                ui.Field(CountdownElement.ModeField);
                ui.Field(CountdownElement.DisplayStyleField);
                ui.Custom(CountdownInspectorHelpers.CreateDateTimePickers);
                ui.Field(CountdownElement.RepeatAnnuallyField);
                ui.Field(CountdownElement.ShowSecondsField);
                ui.Field(CountdownElement.ShowPercentField);
                ui.Row(static r => {
                    r.Field(CountdownElement.StrokeThicknessField, "线条粗细（DIP）");
                    r.Field(CountdownElement.AccentColorField);
                });
                ui.Field(CountdownElement.TimeZoneIdField);
            });
        builder.Service(ServiceScope.Application, static () => new AudioCaptureService());
        Sources.ValueOperations.Register(builder);
        Sources.ConversionOperations.Register(builder);
        Sources.SignalOperations.Register(builder);
        AudioDriverSources.Register(builder);
        MediaCoverDriver.Register(builder);
        ResourceSequenceDriver.Register(builder);
        builder.Element<AudioVisualizerElement, AudioVisualizerView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.SoundWaveCircle, FontSize = 16 })
            .Preview()
            .Inspector("音频频谱设置", static ui => {
                ui.Field(AudioVisualizerElement.StyleField, stacked: true);
                ui.Row(static r => {
                    r.Owned(static m => m.FillModel, "主色画刷");
                    r.CustomMulti(static (targets, context) => {
                        var children = targets.Select(static t => t.PeakFillModel).ToArray();
                        var editor = targets.Count == 1
                            ? context.EditOwned(children[0])
                            : context.TryEditOwnedMulti(children);
                        if (editor == null) return null;
                        var wrapper = new Avalonia.Controls.StackPanel {
                            Spacing = 4,
                            Children = {
                                new Avalonia.Controls.TextBlock { Text = "峰值 / 描边画刷", FontSize = 12, FontWeight = Avalonia.Media.FontWeight.Medium },
                                editor
                            }
                        };
                        void SyncVisibility() => wrapper.IsVisible = targets.All(static t => t.Style != VisualizerStyle.Ring);
                        void OnChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e) {
                            if (e.PropertyName == nameof(AudioVisualizerElement.Style))
                                SyncVisibility();
                        }
                        foreach (var t in targets) t.PropertyChanged += OnChanged;
                        context.Lifetime.Register(() => {
                            foreach (var t in targets) t.PropertyChanged -= OnChanged;
                        });
                        SyncVisibility();
                        return wrapper;
                    });
                });
                ui.Field(AudioVisualizerElement.BarCountField);
                ui.Field(AudioVisualizerElement.SensitivityField);
                ui.Field(AudioVisualizerElement.SmoothingField);
                ui.Field(AudioVisualizerElement.BarSpacingField, "条柱间距（DIP）");
                ui.Field(AudioVisualizerElement.CornerRadiusField, "圆角半径（DIP）");
                ui.Field(AudioVisualizerElement.RingInnerRadiusField);
                ui.Field(AudioVisualizerElement.ShowPeaksField);
                ui.Field(AudioVisualizerElement.MirrorField);
                ui.Field(AudioVisualizerElement.HideWhenSilentField);
            });
        builder.Element<SkiaShaderElement, SkiaShaderView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.ImageSparkle, FontSize = 16 })
            .Preview()
            .Inspector("着色器底纹设置", static ui => {
                ui.CustomMulti(SkiaShaderInspectorHelpers.CreatePresetSelector);
                ui.Row(static r => {
                    r.Field(SkiaShaderElement.Color1Field);
                    r.Field(SkiaShaderElement.Color2Field);
                });
                ui.Row(static r => {
                    r.Field(SkiaShaderElement.Color3Field);
                    r.Field(SkiaShaderElement.Color4Field);
                });
                ui.Field(SkiaShaderElement.SpeedField);
                ui.Field(SkiaShaderElement.ScaleField);
                ui.Field(SkiaShaderElement.IntensityField, "强度（%）");
                ui.Field(SkiaShaderElement.ComplexityField, "复杂度（%）");
                ui.Row(static r => {
                    r.Field(SkiaShaderElement.IsPlayingField);
                    r.Field(SkiaShaderElement.PointerReactiveField);
                });
                ui.Custom(SkiaShaderInspectorHelpers.CreateCustomSkslEditor);
            });
        builder.Service(ServiceScope.Application, static () => new MediaSessionService());
        builder.Element<NowPlayingElement, NowPlayingView>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.MusicNote2Play, FontSize = 16 })
            .Creator(static _ => ValueTask.FromResult<NowPlayingElement?>(NowPlayingElement.CreateDefault()))
            .Preview()
            .Inspector("正在播放设置", static ui => {
                ui.Field(NowPlayingElement.LayoutField, stacked: true);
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

    static readonly Guid SlideshowSource = new("2ded9447-9419-457f-b02e-5644ed57b058");

    static void SetSlideshowSource(PrefabElement instance, ResourceCollection source) =>
        instance.SetOverride(SlideshowSource, DriverValue.FromResource(MediaFiles.Media, source));

    static SceneDocument Slideshow(PluginRegistry _) {
        var media = new MediaElement {
            Stretch = Stretch.UniformToFill,
            Transition = { Kind = TransitionKind.CrossFade, Duration = 1.2 }
        };
        var document = Wallpaper(media, "幻灯片");
        var element = $"element:{media.Id:D}";
        document.Parameters = [
            new(SlideshowSource, "媒体来源", "", $"{element}/field:{MediaElement.SourceField.Id}"),
            new(new Guid("63ddff05-bd2f-4ebd-92f2-f3db6c234cbc"), "切换间隔（秒）", "", $"{element}/field:{SequenceControls.IntervalField.Id}"),
            new(new Guid("fff6709f-644a-42df-98d5-7ce225249919"), "过渡时长（秒）", "", $"{element}/owned:transition/field:{MediaTransition.DurationField.Id}"),
            new(new Guid("efa47d84-0b32-473f-ac17-36c95b4fc032"), "随机播放", "", $"{element}/field:{SequenceControls.ShuffleField.Id}"),
            new(new Guid("7dcb9f65-800c-46c1-b60e-a506d922d024"), "缩放模式", "", $"{element}/field:{MediaElement.StretchField.Id}"),
            new(new Guid("59613d1d-3037-4126-99b6-75acdf71adeb"), "水平对齐", "", $"{element}/field:{MediaElement.AlignmentXField.Id}"),
            new(new Guid("41c7c5df-f858-4c2d-8673-e2658260de09"), "垂直对齐", "", $"{element}/field:{MediaElement.AlignmentYField.Id}")
        ];
        return document;
    }

    static SceneDocument FloatingClock() {
        var root = new ContainerElement { Name = "悬浮时钟" };
        var clock = new ClockElement { Name = "时间", Format = "HH:mm" };
        clock.Modifiers.Add(new TypographyModifier {
            FontSize = 48, FontWeight = FontWeight.SemiBold, Foreground = new SolidSpec(Colors.White)
        });
        clock.Modifiers.Add(new ShadowModifier { Color = Color.FromArgb(155, 0, 12, 36), BlurRadius = 16, OffsetY = 4 });
        clock.Modifiers.Add(new ParallaxModifier { StrengthX = 10, StrengthY = 6, Smoothness = 0.14 });
        root.Children.Add(clock);
        var placement = ((FreeArrangement)root.Arrangement).GetPlacement(clock);
        placement.HorizontalPin = HorizontalPin.Center;
        placement.VerticalPin = VerticalPin.Center;
        return new SceneDocument(root) {
            Parameters = [new ParameterDefinition(new Guid("480b6942-9aae-410b-9342-3f16ae4f8463"), "时间格式", "",
                $"element:{clock.Id:D}/field:{ClockElement.FormatField.Id}")]
        };
    }

    static SceneDocument Wallpaper(Element media, string name) {
        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        media.Name = name;
        root.Children.Add(media);
        ((FreeArrangement)root.Arrangement).GetPlacement(media).SetFill();
        return new SceneDocument(root);
    }
}
