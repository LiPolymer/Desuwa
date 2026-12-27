using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Clock;

[Element("clock", "时钟", "时间")]
public sealed partial class ClockElement : Element, ITextElement {
    static readonly PropertyType<string> FormatType =
        Properties.Text.WithPlaceholder("HH:mm:ss").WithValidator(IsValidFormat);

    public override PresentationActivity Activity => PresentationActivity.OnChange;

    [ModelProperty("format", "时间格式", Type = nameof(FormatType), Drivable = true, ShowInInspector = false)]
    public partial string Format { get; set; } = "HH:mm:ss";
    [ModelProperty("timeZoneId", "时区", Type = "CoreProperties.TimeZone", ShowInInspector = false)]
    public partial string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;

    internal static bool IsValidFormat(string? format) =>
        FormatTime(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, format) is not null;

    internal static string? FormatTime(DateTimeOffset now, TimeZoneInfo zone, string? format) {
        if (string.IsNullOrWhiteSpace(format))
            return null;
        try {
            return TimeZoneInfo.ConvertTime(now, zone).ToString(format);
        } catch (FormatException) {
            return null;
        }
    }
}
