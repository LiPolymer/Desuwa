using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Clock;

public sealed partial class ClockElement : Element, ITextElement {
    static readonly PropertyType<string> ZoneType = Properties.Text
        .WithValidator(static id => !string.IsNullOrEmpty(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out _));

    internal static readonly ModelField<string> FormatField = new(
        "format", "时间格式",
        Properties.Text.WithPlaceholder("HH:mm:ss").WithValidator(IsValidFormat),
        "HH:mm:ss",
        drivable: true,
        showInInspector: false);

    internal static readonly ModelField<string> ZoneField = new(
        "timeZoneId", "时区",
        ZoneType,
        TimeZoneInfo.Local.Id,
        showInInspector: false);

    public override PresentationActivity Activity => PresentationActivity.OnChange;

    [ObservableProperty] public partial string Format { get; set; } = "HH:mm:ss";
    [ObservableProperty] public partial string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;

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
