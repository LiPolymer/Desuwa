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
        builder.Arrangement<FreeArrangement>("free")
            .Catalog("自由布局")
            .Presenter(static layout => new FreeArrangementPresenter(layout))
            .PlacementGizmo<FreePlacementGizmo>()
            .PositionChild(static (layout, child, position) => {
                var placement = layout.GetPlacement(child);
                placement.HorizontalPin = HorizontalPin.Left;
                placement.VerticalPin = VerticalPin.Top;
                placement.Left = position.X;
                placement.Top = position.Y;
            })
            .Placement(static (layout, child) => layout.GetPlacement(child))
            .State(write: WriteFreePlacement, read: ReadFreePlacement)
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

    static double Finite(double value) => double.IsFinite(value)
        ? value : throw new JsonException("Free placement coordinates must be finite.");

    static double ReadOptionalFinite(JsonObject data, string key) =>
        data[key] == null ? 0 : Finite(Required<double>(data, key));

    static void WriteFreePlacement(FreePlacement placement, JsonObject data) {
        data.Remove("x");
        data.Remove("y");
        data.Remove("left");
        data.Remove("right");
        data.Remove("offsetX");
        data.Remove("top");
        data.Remove("bottom");
        data.Remove("offsetY");
        data.Remove("width");
        data.Remove("height");

        data["hPin"] = placement.HorizontalPin switch {
            HorizontalPin.Left => "left",
            HorizontalPin.Center => "center",
            HorizontalPin.Right => "right",
            HorizontalPin.Stretch => "stretch",
            _ => throw new JsonException("Invalid horizontal pin.")
        };
        data["vPin"] = placement.VerticalPin switch {
            VerticalPin.Top => "top",
            VerticalPin.Center => "center",
            VerticalPin.Bottom => "bottom",
            VerticalPin.Stretch => "stretch",
            _ => throw new JsonException("Invalid vertical pin.")
        };

        switch (placement.HorizontalPin) {
            case HorizontalPin.Left:
                data["left"] = Finite(placement.Left);
                WriteDimension(data, "width", placement.Width);
                break;
            case HorizontalPin.Right:
                data["right"] = Finite(placement.Right);
                WriteDimension(data, "width", placement.Width);
                break;
            case HorizontalPin.Center:
                data["offsetX"] = Finite(placement.OffsetX);
                WriteDimension(data, "width", placement.Width);
                break;
            case HorizontalPin.Stretch:
                data["left"] = Finite(placement.Left);
                data["right"] = Finite(placement.Right);
                break;
        }

        switch (placement.VerticalPin) {
            case VerticalPin.Top:
                data["top"] = Finite(placement.Top);
                WriteDimension(data, "height", placement.Height);
                break;
            case VerticalPin.Bottom:
                data["bottom"] = Finite(placement.Bottom);
                WriteDimension(data, "height", placement.Height);
                break;
            case VerticalPin.Center:
                data["offsetY"] = Finite(placement.OffsetY);
                WriteDimension(data, "height", placement.Height);
                break;
            case VerticalPin.Stretch:
                data["top"] = Finite(placement.Top);
                data["bottom"] = Finite(placement.Bottom);
                break;
        }
    }

    static void ReadFreePlacement(FreePlacement placement, JsonObject data) {
        if (!data.ContainsKey("hPin") && !data.ContainsKey("vPin") &&
            data.ContainsKey("x") && data.ContainsKey("y")) {
            var x = Finite(Required<double>(data, "x"));
            var y = Finite(Required<double>(data, "y"));
            placement.HorizontalPin = HorizontalPin.Left;
            placement.VerticalPin = VerticalPin.Top;
            placement.Left = x;
            placement.Top = y;
            placement.Width = ReadDimension(data, "width");
            placement.Height = ReadDimension(data, "height");
            return;
        }

        var hPin = data["hPin"] == null
            ? HorizontalPin.Left
            : Required<string>(data, "hPin") switch {
                "left" => HorizontalPin.Left,
                "center" => HorizontalPin.Center,
                "right" => HorizontalPin.Right,
                "stretch" => HorizontalPin.Stretch,
                _ => throw new JsonException("Invalid horizontal pin.")
            };
        var vPin = data["vPin"] == null
            ? VerticalPin.Top
            : Required<string>(data, "vPin") switch {
                "top" => VerticalPin.Top,
                "center" => VerticalPin.Center,
                "bottom" => VerticalPin.Bottom,
                "stretch" => VerticalPin.Stretch,
                _ => throw new JsonException("Invalid vertical pin.")
            };

        placement.HorizontalPin = hPin;
        placement.VerticalPin = vPin;
        switch (hPin) {
            case HorizontalPin.Left:
                placement.Left = ReadOptionalFinite(data, "left");
                placement.Width = ReadDimension(data, "width");
                break;
            case HorizontalPin.Right:
                placement.Right = ReadOptionalFinite(data, "right");
                placement.Width = ReadDimension(data, "width");
                break;
            case HorizontalPin.Center:
                placement.OffsetX = ReadOptionalFinite(data, "offsetX");
                placement.Width = ReadDimension(data, "width");
                break;
            case HorizontalPin.Stretch:
                placement.Left = ReadOptionalFinite(data, "left");
                placement.Right = ReadOptionalFinite(data, "right");
                placement.Width = null;
                break;
        }

        switch (vPin) {
            case VerticalPin.Top:
                placement.Top = ReadOptionalFinite(data, "top");
                placement.Height = ReadDimension(data, "height");
                break;
            case VerticalPin.Bottom:
                placement.Bottom = ReadOptionalFinite(data, "bottom");
                placement.Height = ReadDimension(data, "height");
                break;
            case VerticalPin.Center:
                placement.OffsetY = ReadOptionalFinite(data, "offsetY");
                placement.Height = ReadDimension(data, "height");
                break;
            case VerticalPin.Stretch:
                placement.Top = ReadOptionalFinite(data, "top");
                placement.Bottom = ReadOptionalFinite(data, "bottom");
                placement.Height = null;
                break;
        }
    }

    static void ValidateClock(string format, string timeZoneId) {
        if (ClockElement.FormatTime(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, format) is null)
            throw new JsonException("Invalid clock format.");
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new JsonException("A clock requires a time zone ID.");
    }
}
