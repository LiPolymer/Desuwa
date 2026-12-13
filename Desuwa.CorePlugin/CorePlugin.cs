using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Arrangements;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.CorePlugin.Sources.Files;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Folder;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Note;
using Desuwa.CorePlugin.Elements.Shortcut;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.CorePlugin.Elements.SystemStats;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Hover;
using Desuwa.CorePlugin.Modifiers.Motion;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.Framework.Plugins;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin;

public sealed class CorePlugin(TimeProvider? timeProvider = null) : IPlugin {
    public string Id => "desuwa.core";

    public void Register(PluginBuilder builder) {
        AppearanceModifiers.Register(builder);
        TypographyModifier.Register(builder);
        MotionModifiers.Register(builder);
        HoverModifiers.Register(builder);
        builder.Element<ContainerElement>("container")
            .Catalog("容器", "布局", static () => new FASymbolIcon { Symbol = FASymbol.DockLeft, FontSize = 16 })
            .View(ContainerView.Create)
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
        builder.Arrangement<FreeArrangement>("free")
            .Catalog("自由布局")
            .Presenter(static layout => new FreeArrangementPresenter(layout))
            .PlacementGizmo<FreePlacementGizmo>()
            .PositionChild(static (layout, child, position) => {
                var placement = layout.GetPlacement(child);
                placement.X = position.X;
                placement.Y = position.Y;
            })
            .Placement(static (layout, child) => layout.GetPlacement(child))
            .State(write: static (placement, data) => {
                ValidatePosition(placement.X, placement.Y);
                data["x"] = placement.X;
                data["y"] = placement.Y;
                WriteDimension(data, "width", placement.Width);
                WriteDimension(data, "height", placement.Height);
            }, read: static (placement, data) => {
                var x = Required<double>(data, "x");
                var y = Required<double>(data, "y");
                ValidatePosition(x, y);
                placement.X = x;
                placement.Y = y;
                placement.Width = ReadDimension(data, "width");
                placement.Height = ReadDimension(data, "height");
            })
            .Inspector<FreePlacementInspector>("位置与尺寸 · 自由布局")
            .MultiInspector<FreePlacementMultiInspector>("整体偏移");
        Layouts.Register(builder);
        builder.Service(static () => new FileIcons());
        builder.Service(static () => new DirectoryWatcher());
        builder.Element<FolderViewElement>("folder-view")
            .Catalog("文件夹视图", "文件", static () => new FASymbolIcon { Symbol = FASymbol.Folder, FontSize = 16 },
                creator: static async context => {
                    var path = await FolderInspector.PickFolder(context.Owner);
                    return path is null || context.CancellationToken.IsCancellationRequested
                        ? null : new FolderViewElement { Path = path };
                })
            .View<FolderView>()
            .State(FolderViewState.Write, FolderViewState.Read)
            .Inspector<FolderInspector>("文件夹视图设置");
        builder.Service(() => new ClockService(timeProvider ?? TimeProvider.System));
        builder.Element<ClockElement>("clock")
            .Catalog("时钟", "时间", static () => new FASymbolIcon { Symbol = FASymbol.Clock, FontSize = 16 })
            .View<ClockView>()
            .State(write: static (clock, data) => {
                ValidateClock(clock.Format, clock.TimeZoneId);
                data["format"] = clock.Format;
                data["timeZoneId"] = clock.TimeZoneId;
            }, read: static (clock, data) => {
                var format = Required<string>(data, "format");
                var timeZoneId = Required<string>(data, "timeZoneId");
                ValidateClock(format, timeZoneId);
                clock.Format = format;
                clock.TimeZoneId = timeZoneId;
            })
            .Inspector<ClockInspector>("时钟设置");
        builder.Element<NoteElement>("note")
            .Catalog("便签", "文本", static () => new FASymbolIcon { Symbol = FASymbol.Memo, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<NoteElement?>(NoteElement.CreateDefault()))
            .View<NoteView>()
            .State(NoteState.Write, NoteState.Read)
            .Inspector<NoteInspector>("便签设置");
        builder.Element<ImageElement>("image")
            .Catalog("图片 / 动图", "媒体", static () => new FASymbolIcon { Symbol = FASymbol.Image, FontSize = 16 },
                creator: static async context => {
                    var path = await ImageInspector.PickImage(context.Owner);
                    return path is null || context.CancellationToken.IsCancellationRequested
                        ? null : new ImageElement { Path = path };
                })
            .View<ImageView>()
            .State(ImageState.Write, ImageState.Read)
            .Inspector<ImageInspector>("图片设置");
        builder.Element<ShortcutElement>("shortcut")
            .Catalog("快捷方式", "文件", static () => new FASymbolIcon { Symbol = FASymbol.Link, FontSize = 16 })
            .View<ShortcutView>()
            .State(ShortcutState.Write, ShortcutState.Read)
            .Inspector<ShortcutInspector>("快捷方式设置");
        builder.Element<SlideshowElement>("slideshow")
            .Catalog("幻灯片壁纸", "壁纸", static () => new FASymbolIcon { Symbol = FASymbol.SlideShow, FontSize = 16 },
                creator: static async context => {
                    var path = await FolderInspector.PickFolder(context.Owner);
                    return path is null || context.CancellationToken.IsCancellationRequested
                        ? null : new SlideshowElement { FolderPath = path };
                })
            .View<SlideshowView>()
            .State(SlideshowState.Write, SlideshowState.Read)
            .Inspector<SlideshowInspector>("幻灯片壁纸设置");
        builder.Element<VideoElement>("video")
            .Catalog("视频壁纸", "壁纸", static () => new FASymbolIcon { Symbol = FASymbol.Video, FontSize = 16 },
                creator: static async context => {
                    var path = await VideoInspector.PickVideo(context.Owner);
                    return path is null || context.CancellationToken.IsCancellationRequested
                        ? null : new VideoElement { Path = path };
                })
            .View<VideoView>()
            .State(VideoState.Write, VideoState.Read)
            .Inspector<VideoInspector>("视频壁纸设置");
        builder.Service(static () => new SystemStatsService());
        builder.Element<SystemStatsElement>("system-stats")
            .Catalog("系统状态", "信息", static () => new FASymbolIcon { Symbol = FASymbol.Sync, FontSize = 16 },
                creator: static _ => ValueTask.FromResult<SystemStatsElement?>(SystemStatsElement.CreateDefault()))
            .View<SystemStatsView>()
            .State(SystemStatsState.Write, SystemStatsState.Read)
            .Inspector<SystemStatsInspector>("系统状态设置");
    }

    internal static T Required<T>(JsonObject data, string key) =>
        data[key] is JsonValue value && value.TryGetValue<T>(out var result)
            ? result
            : throw new JsonException($"Missing or invalid '{key}'.");

    static void WriteDimension(JsonObject data, string key, double? dimension) {
        if (dimension is { } value)
            data[key] = Dimension(value);
        else
            data.Remove(key);
    }

    static double? ReadDimension(JsonObject data, string key) =>
        data[key] == null ? null : Dimension(Required<double>(data, key));

    static double Dimension(double value) => value is >= FreePlacement.MinDimension and <= FreePlacement.MaxDimension
        ? value : throw new JsonException("Free placement dimensions must be between 1 and 16384 DIP.");

    static void ValidatePosition(double x, double y) {
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new JsonException("Free placement coordinates must be finite.");
    }

    static void ValidateClock(string format, string timeZoneId) {
        if (ClockElement.FormatTime(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, format) is null)
            throw new JsonException("Invalid clock format.");
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new JsonException("A clock requires a time zone ID.");
    }
}
