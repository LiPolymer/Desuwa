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
        builder.Element<ContainerElement>("container")
            .Catalog("容器", "布局", static () => new FluentIcon { Icon = FluentGlyph.Board, FontSize = 16 })
            .View(static (model, context) => new ContainerView(model, context))
            .Preview()
            .Field(ContainerElement.OverflowField, static m => m.Overflow, static (m, v) => m.Overflow = v)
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
        builder.Element<FolderViewElement>("folder-view")
            .Catalog("文件夹视图", "文件", static () => new FluentIcon { Icon = FluentGlyph.Folder, FontSize = 16 },
                creator: static async context => {
                    var path = await FolderInspector.PickFolder(context.Owner);
                    return path is null || context.Lifetime.IsCancellationRequested
                        ? null : new FolderViewElement { Path = path };
                })
            .View<FolderView>()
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
        builder.Element<ClockElement>("clock")
            .Catalog("时钟", "时间", static () => new FluentIcon { Icon = FluentGlyph.Clock, FontSize = 16 })
            .View<ClockView>()
            .Preview()
            .Field(ClockElement.FormatField, static clock => clock.Format, static (clock, value) => clock.Format = value)
            .Field(ClockElement.ZoneField, static clock => clock.TimeZoneId, static (clock, value) => clock.TimeZoneId = value)
            .Inspector("时钟设置", static ui => {
                ui.Field(ClockElement.FormatField);
                ui.Custom(static (target, context) => ClockInspector.BuildFormatPreview(target, context));
                ui.Field(ClockElement.ZoneField);
            });
        builder.Element<NoteElement>("note")
            .Catalog("便签", "文本", static () => new FluentIcon { Icon = FluentGlyph.Note, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<NoteElement?>(NoteElement.CreateDefault()))
            .View<NoteView>()
            .Field(NoteElement.TitleField, static m => m.Title, static (m, v) => m.Title = v)
            .Field(NoteElement.TextField, static m => m.Text, static (m, v) => m.Text = v)
            .Field(NoteElement.TextAlignmentField, static m => m.TextAlignment, static (m, v) => m.TextAlignment = v)
            .Field(NoteElement.WrapTextField, static m => m.WrapText, static (m, v) => m.WrapText = v)
            .Field(NoteElement.LineHeightField, static m => m.LineHeight, static (m, v) => m.LineHeight = v)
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
        builder.Service<IImageResourceService>(static services => new ImageResourceService(services));
        builder.Service(static () => new ImagePlaybackService());
        builder.Diagnostics(static () => new VideoDiagnosticsProbe());
        builder.Diagnostics(static () => new ImageDiagnosticsProbe());
        builder.Element<ImageElement>("image")
            .Catalog("图片 / 动图", "媒体", static () => new FluentIcon { Icon = FluentGlyph.Image, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.ImageSlot, context.Lifetime);
                    return source == null ? null : new ImageElement { Source = source };
                })
            .Field(ImageElement.SourceField, static m => m.Source, static (m, v) => m.Source = v)
            .Field(ImageElement.StretchField, static m => m.Stretch, static (m, v) => m.Stretch = v)
            .Field(ImageElement.AlignmentXField, static m => m.AlignmentX, static (m, v) => m.AlignmentX = v)
            .Field(ImageElement.AlignmentYField, static m => m.AlignmentY, static (m, v) => m.AlignmentY = v)
            .Field(ImageElement.InterpolationField, static m => m.InterpolationMode, static (m, v) => m.InterpolationMode = v)
            .View<ImageView>()
            .Preview(PreviewMedia.Image)
            .Field(ImageElement.IsPlayingField, static image => image.IsPlaying, static (image, value) => image.IsPlaying = value)
            .Field(ImageElement.PlaybackSpeedField, static image => image.PlaybackSpeed, static (image, value) => image.PlaybackSpeed = value)
            .Inspector("图片设置", static ui => {
                ui.Field(ImageElement.SourceField);
                ui.Row(static r => {
                    r.Field(ImageElement.StretchField);
                    r.Field(ImageElement.InterpolationField);
                });
                ui.Row(static r => {
                    r.Field(ImageElement.AlignmentXField);
                    r.Field(ImageElement.AlignmentYField);
                });
                ui.Custom(static (target, context) => ImageInspector.BuildAnimationSection(target, context));
            });
        builder.Element<ShortcutElement>("shortcut")
            .Catalog("快捷方式", "文件", static () => new FluentIcon { Icon = FluentGlyph.Link, FontSize = 16 })
            .View<ShortcutView>()
            .Field(ShortcutElement.TargetField, static m => m.Target, static (m, v) => m.Target = v)
            .Field(ShortcutElement.LabelField, static m => m.Label, static (m, v) => m.Label = v)
            .Field(ShortcutElement.IconSizeField, static m => m.IconSize, static (m, v) => m.IconSize = v)
            .Field(ShortcutElement.LayoutField, static m => m.Layout, static (m, v) => m.Layout = v)
            .Inspector("快捷方式设置", static ui => {
                ui.Field(ShortcutElement.TargetField);
                ui.Custom(static (target, context) => ShortcutInspector.BuildPickButtons(target, context.Lifetime));
                ui.Field(ShortcutElement.LabelField);
                ui.Row(static r => {
                    r.Field(ShortcutElement.IconSizeField);
                    r.Field(ShortcutElement.LayoutField);
                });
            });
        builder.Element<SlideshowElement>("slideshow")
            .Catalog("幻灯片壁纸", "壁纸", static () => new FluentIcon { Icon = FluentGlyph.SlidePlay, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.AlbumSlot, context.Lifetime);
                    return source == null ? null : new SlideshowElement { Source = source };
                })
            .Field(SlideshowElement.SourceField, static m => m.Source, static (m, v) => m.Source = v)
            .Field(SlideshowElement.IntervalSecondsField, static m => m.IntervalSeconds, static (m, v) => m.IntervalSeconds = v)
            .Field(SlideshowElement.TransitionMsField, static m => m.TransitionMs, static (m, v) => m.TransitionMs = v)
            .View<SlideshowView>()
            .Preview(PreviewMedia.Slideshow)
            .Field(SlideshowElement.ShuffleField, static m => m.Shuffle, static (m, v) => m.Shuffle = v)
            .Field(SlideshowElement.StretchField, static m => m.Stretch, static (m, v) => m.Stretch = v)
            .Field(SlideshowElement.AlignmentXField, static m => m.AlignmentX, static (m, v) => m.AlignmentX = v)
            .Field(SlideshowElement.AlignmentYField, static m => m.AlignmentY, static (m, v) => m.AlignmentY = v)
            .Inspector("幻灯片壁纸设置", static ui => {
                ui.Field(SlideshowElement.SourceField);
                ui.Custom(static (target, context) => SlideshowInspector.BuildStatusBar(target, context));
                ui.Row(static r => {
                    r.Field(SlideshowElement.IntervalSecondsField);
                    r.Field(SlideshowElement.TransitionMsField);
                });
                ui.Field(SlideshowElement.ShuffleField);
                ui.Field(SlideshowElement.StretchField);
                ui.Row(static r => {
                    r.Field(SlideshowElement.AlignmentXField);
                    r.Field(SlideshowElement.AlignmentYField);
                });
            });
        builder.Element<VideoElement>("video")
            .Catalog("视频壁纸", "壁纸", static () => new FluentIcon { Icon = FluentGlyph.Video, FontSize = 16 },
                creator: static async context => {
                    var source = await FilePicker.PickAsync(context.Owner, context.Services, MediaFiles.VideoSlot, context.Lifetime);
                    return source == null ? null : new VideoElement { Source = source };
                })
            .Field(VideoElement.SourceField, static m => m.Source, static (m, v) => m.Source = v)
            .Field(VideoElement.StretchField, static m => m.Stretch, static (m, v) => m.Stretch = v)
            .Field(VideoElement.InterpolationField, static m => m.InterpolationMode, static (m, v) => m.InterpolationMode = v)
            .Field(VideoElement.AlignmentXField, static m => m.AlignmentX, static (m, v) => m.AlignmentX = v)
            .Field(VideoElement.AlignmentYField, static m => m.AlignmentY, static (m, v) => m.AlignmentY = v)
            .Field(VideoElement.SyncGroupField, static m => m.SyncGroup, static (m, v) => m.SyncGroup = v)
            .View<VideoView>()
            .Preview(PreviewMedia.Video)
            .Field(VideoElement.IsMutedField, static m => m.IsMuted, static (m, v) => m.IsMuted = v)
            .Field(VideoElement.VolumeField, static m => m.Volume, static (m, v) => m.Volume = v,
                visible: static m => !m.IsMuted)
            .Field(VideoElement.PlaybackSpeedField, static m => m.PlaybackSpeed, static (m, v) => m.PlaybackSpeed = v,
                visible: static m => string.IsNullOrEmpty(m.SyncGroup))
            .Field(VideoElement.IsLoopingField, static m => m.IsLooping, static (m, v) => m.IsLooping = v)
            .Field(VideoElement.DisableAlphaField, static m => m.DisableAlpha, static (m, v) => m.DisableAlpha = v)
            .Inspector("视频壁纸设置", static ui => {
                ui.Field(VideoElement.SourceField);
                ui.Custom(static (target, context) => VideoInspector.BuildStatus(target, context.Lifetime));
                ui.Row(static r => {
                    r.Field(VideoElement.IsMutedField);
                    r.Field(VideoElement.IsLoopingField);
                });
                ui.Field(VideoElement.DisableAlphaField);
                ui.Row(static r => {
                    r.Field(VideoElement.VolumeField);
                    r.Field(VideoElement.PlaybackSpeedField);
                });
                ui.Custom(static (target, context) => VideoInspector.BuildSyncGroupEditor(target, context));
                ui.Row(static r => {
                    r.Field(VideoElement.StretchField);
                    r.Field(VideoElement.InterpolationField);
                });
                ui.Row(static r => {
                    r.Field(VideoElement.AlignmentXField);
                    r.Field(VideoElement.AlignmentYField);
                });
            });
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
            .Field(ShapeElement.KindField, static m => m.Kind, static (m, v) => m.Kind = v)
            .Field(ShapeElement.CornerRadiusField, static m => m.CornerRadius, static (m, v) => m.CornerRadius = v,
                visible: static m => m.Kind == ShapeKind.Rectangle)
            .Field(ShapeElement.StrokeThicknessField, static m => m.StrokeThickness, static (m, v) => m.StrokeThickness = v)
            .Field(ShapeElement.SidesField, static m => m.Sides, static (m, v) => m.Sides = v,
                visible: static m => m.Kind is ShapeKind.Polygon or ShapeKind.Star)
            .Field(ShapeElement.InnerRadiusRatioField, static m => m.InnerRadiusRatio, static (m, v) => m.InnerRadiusRatio = v,
                visible: static m => m.Kind == ShapeKind.Star)
            .Field(ShapeElement.StartAngleField, static m => m.StartAngle, static (m, v) => m.StartAngle = v,
                visible: static m => m.Kind == ShapeKind.Arc)
            .Field(ShapeElement.SweepAngleField, static m => m.SweepAngle, static (m, v) => m.SweepAngle = v,
                visible: static m => m.Kind == ShapeKind.Arc)
            .Field(ShapeElement.LineAngleField, static m => m.LineAngle, static (m, v) => m.LineAngle = v,
                visible: static m => m.Kind == ShapeKind.Line)
            .Field(ShapeElement.DashedField, static m => m.Dashed, static (m, v) => m.Dashed = v)
            .Field(ShapeElement.DashLengthField, static m => m.DashLength, static (m, v) => m.DashLength = v,
                visible: static m => m.Dashed)
            .Field(ShapeElement.DashGapField, static m => m.DashGap, static (m, v) => m.DashGap = v,
                visible: static m => m.Dashed)
            .Field(ShapeElement.PathDataField, static m => m.PathData, static (m, v) => m.PathData = v,
                visible: static m => m.Kind == ShapeKind.CustomPath)
            .Field(ShapeElement.PathStretchField, static m => m.PathStretch, static (m, v) => m.PathStretch = v,
                visible: static m => m.Kind == ShapeKind.CustomPath)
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
        builder.Element<PatternElement>("pattern")
            .Catalog("平铺图案", "图形", static () => new FluentIcon { Icon = FluentGlyph.GridDots, FontSize = 16 })
            .View<PatternView>()
            .Preview()
            .Gizmo<PatternGizmo>()
            .Field(PatternElement.KindField, static m => m.Kind, static (m, v) => m.Kind = v)
            .Field(PatternElement.PitchField, static m => m.Pitch, static (m, v) => m.Pitch = v)
            .Field(PatternElement.WeightPercentField, static m => m.WeightPercent, static (m, v) => m.WeightPercent = v)
            .Field(PatternElement.MotifAngleField, static m => m.MotifAngle, static (m, v) => m.MotifAngle = v,
                visible: static m => m.Kind != PatternKind.Dots)
            .Field(PatternElement.ColorField, static m => m.Color, static (m, v) => m.Color = v)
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
        builder.Element<TypographyElement>("art-text")
            .Catalog("艺术字", "文本", static () => new FluentIcon { Icon = FluentGlyph.DrawText, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<TypographyElement?>(TypographyElement.CreateDefault()))
            .Owned("fill", static m => m.FillModel)
            .Owned("stroke", static m => m.StrokeModel)
            .View<TypographyView>()
            .Preview()
            .Field(TypographyElement.TextField, static m => m.Text, static (m, v) => m.Text = v)
            .Field(TypographyElement.TextAlignmentField, static m => m.TextAlignment, static (m, v) => m.TextAlignment = v)
            .Field(TypographyElement.LetterSpacingField, static m => m.LetterSpacing, static (m, v) => m.LetterSpacing = v)
            .Field(TypographyElement.LineHeightField, static m => m.LineHeight, static (m, v) => m.LineHeight = v)
            .Field(TypographyElement.VerticalField, static m => m.Vertical, static (m, v) => m.Vertical = v)
            .Field(TypographyElement.UppercaseField, static m => m.Uppercase, static (m, v) => m.Uppercase = v)
            .Field(TypographyElement.WrapTextField, static m => m.WrapText, static (m, v) => m.WrapText = v)
            .Field(TypographyElement.StrokeThicknessField, static m => m.StrokeThickness, static (m, v) => m.StrokeThickness = v)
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
        builder.Element<CalendarElement>("calendar")
            .Catalog("日历", "时间", static () => new FluentIcon { Icon = FluentGlyph.CalendarMonth, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<CalendarElement?>(CalendarElement.CreateDefault()))
            .View<CalendarView>()
            .Preview()
            .Field(CalendarElement.LayoutField, static m => m.Layout, static (m, v) => m.Layout = v)
            .Field(CalendarElement.FirstDayOfWeekField, static m => m.FirstDayOfWeek, static (m, v) => m.FirstDayOfWeek = v)
            .Field(CalendarElement.ShowHeaderField, static m => m.ShowHeader, static (m, v) => m.ShowHeader = v)
            .Field(CalendarElement.ShowWeekdayNamesField, static m => m.ShowWeekdayNames, static (m, v) => m.ShowWeekdayNames = v)
            .Field(CalendarElement.ShowAdjacentMonthDaysField, static m => m.ShowAdjacentMonthDays, static (m, v) => m.ShowAdjacentMonthDays = v,
                visible: static m => m.Layout == CalendarLayout.MonthGrid)
            .Field(CalendarElement.ShowLunarField, static m => m.ShowLunar, static (m, v) => m.ShowLunar = v)
            .Field(CalendarElement.HighlightWeekendsField, static m => m.HighlightWeekends, static (m, v) => m.HighlightWeekends = v)
            .Field(CalendarElement.AccentColorField, static m => m.AccentColor, static (m, v) => m.AccentColor = v)
            .Field(CalendarElement.TimeZoneIdField, static m => m.TimeZoneId, static (m, v) => m.TimeZoneId = v)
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
        builder.Element<CountdownElement>("countdown")
            .Catalog("倒计时", "时间", static () => new FluentIcon { Icon = FluentGlyph.Timer, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<CountdownElement?>(CountdownElement.CreateDefault()))
            .View<CountdownView>()
            .Preview()
            .Field(CountdownElement.TitleField, static m => m.Title, static (m, v) => m.Title = v)
            .Field(CountdownElement.ModeField, static m => m.Mode, static (m, v) => m.Mode = v)
            .Field(CountdownElement.DisplayStyleField, static m => m.DisplayStyle, static (m, v) => m.DisplayStyle = v)
            .Field(CountdownElement.TargetDateIsoField, static m => m.TargetDateIso, static (m, v) => m.TargetDateIso = v)
            .Field(CountdownElement.TargetTimeOfDayField, static m => m.TargetTimeOfDay, static (m, v) => m.TargetTimeOfDay = v)
            .Field(CountdownElement.RepeatAnnuallyField, static m => m.RepeatAnnually, static (m, v) => m.RepeatAnnually = v,
                visible: static m => m.Mode == CountdownMode.TargetDate)
            .Field(CountdownElement.ShowSecondsField, static m => m.ShowSeconds, static (m, v) => m.ShowSeconds = v,
                visible: static m => m.Mode is CountdownMode.TargetDate or CountdownMode.DailyTime || !m.ShowPercent)
            .Field(CountdownElement.ShowPercentField, static m => m.ShowPercent, static (m, v) => m.ShowPercent = v)
            .Field(CountdownElement.StrokeThicknessField, static m => m.StrokeThickness, static (m, v) => m.StrokeThickness = v,
                visible: static m => m.DisplayStyle != CountdownDisplayStyle.Digital)
            .Field(CountdownElement.AccentColorField, static m => m.AccentColor, static (m, v) => m.AccentColor = v,
                visible: static m => m.DisplayStyle != CountdownDisplayStyle.Digital)
            .Field(CountdownElement.TimeZoneIdField, static m => m.TimeZoneId, static (m, v) => m.TimeZoneId = v)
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
        builder.Element<AudioVisualizerElement>("audio-visualizer")
            .Catalog("音频频谱", "视觉", static () => new FluentIcon { Icon = FluentGlyph.SoundWaveCircle, FontSize = 16 })
            .Owned("fill", static m => m.FillModel)
            .Owned("peakFill", static m => m.PeakFillModel)
            .View<AudioVisualizerView>()
            .Preview()
            .Field(AudioVisualizerElement.StyleField.WithEditor(static (binding, ctx) => AudioVisualizerInspectorHelpers.EditStyle(binding, ctx.Lifetime)), static m => m.Style, static (m, v) => m.Style = v)
            .Field(AudioVisualizerElement.BarCountField, static m => m.BarCount, static (m, v) => m.BarCount = v)
            .Field(AudioVisualizerElement.SensitivityField, static m => m.Sensitivity, static (m, v) => m.Sensitivity = v)
            .Field(AudioVisualizerElement.SmoothingField, static m => m.Smoothing, static (m, v) => m.Smoothing = v)
            .Field(AudioVisualizerElement.BarSpacingField, static m => m.BarSpacing, static (m, v) => m.BarSpacing = v,
                visible: static m => m.Style != VisualizerStyle.MirrorWave)
            .Field(AudioVisualizerElement.CornerRadiusField, static m => m.CornerRadius, static (m, v) => m.CornerRadius = v,
                visible: static m => m.Style != VisualizerStyle.MirrorWave)
            .Field(AudioVisualizerElement.RingInnerRadiusField, static m => m.RingInnerRadius, static (m, v) => m.RingInnerRadius = v,
                visible: static m => m.Style == VisualizerStyle.Ring)
            .Field(AudioVisualizerElement.ShowPeaksField, static m => m.ShowPeaks, static (m, v) => m.ShowPeaks = v,
                visible: static m => m.Style is VisualizerStyle.Bars or VisualizerStyle.Dots)
            .Field(AudioVisualizerElement.MirrorField, static m => m.Mirror, static (m, v) => m.Mirror = v,
                visible: static m => m.Style != VisualizerStyle.Ring)
            .Field(AudioVisualizerElement.HideWhenSilentField, static m => m.HideWhenSilent, static (m, v) => m.HideWhenSilent = v)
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
        builder.Element<SkiaShaderElement>("skia-shader")
            .Catalog("着色器底纹", "视觉", static () => new FluentIcon { Icon = FluentGlyph.ImageSparkle, FontSize = 16 })
            .View<SkiaShaderView>()
            .Preview()
            .Field(SkiaShaderElement.PresetField, static m => m.Preset, static (m, v) => m.Preset = v)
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
        builder.Element<NowPlayingElement>("now-playing")
            .Catalog("正在播放", "信息", static () => new FluentIcon { Icon = FluentGlyph.MusicNote2Play, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<NowPlayingElement?>(NowPlayingElement.CreateDefault()))
            .View<NowPlayingView>()
            .Preview()
            .Field(NowPlayingElement.LayoutField.WithEditor(static (binding, ctx) => NowPlayingInspector.EditLayout(binding, ctx.Lifetime)), static m => m.Layout, static (m, v) => m.Layout = v)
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
