using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Clock;

public sealed partial class ClockElement : Element, ITextElement {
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
