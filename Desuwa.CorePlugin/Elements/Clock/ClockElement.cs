using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Clock;

public sealed partial class ClockElement : Element, ITextElement {
    internal static readonly ModelField<string> FormatField = new("format", "时间格式", "HH:mm:ss",
        Drivable: true, Transient: true, ShowInInspector: false, Slot: DriverSlot.String("format", "时间格式"));

    internal static readonly ModelField<string> ZoneField = new("timeZoneId", "时区", TimeZoneInfo.Local.Id,
        Choices: [.. TimeZoneInfo.GetSystemTimeZones().Select(zone => new FieldChoice(zone.Id, zone.DisplayName))],
        Transient: true, ShowInInspector: false);

    public override PresentationActivity Activity => PresentationActivity.OnChange;

    [ObservableProperty] public partial string Format { get; set; } = "HH:mm:ss";
    [ObservableProperty] public partial string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;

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
