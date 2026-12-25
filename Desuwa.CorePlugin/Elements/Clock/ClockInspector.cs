using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Clock;

internal static class ClockInspector {
    internal static Control BuildFormatPreview(ClockElement target, InspectorContext context) {
        var service = context.Services.Require<ClockService>();
        TimeZoneInfo? zone = null;

        var previewText = new TextBlock {
            FontFamily = new FontFamily("Consolas"),
            TextWrapping = TextWrapping.Wrap
        };
        var previewRow = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8
        };
        previewRow.Children.Add(new TextBlock {
            Text = "预览", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75
        });
        Grid.SetColumn(previewText, 1);
        previewRow.Children.Add(previewText);

        void ResolveZone(string id) {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out zone))
                zone = null;
        }

        void RenderTime(DateTimeOffset now) {
            previewText.Text = zone is not null
                ? ClockElement.FormatTime(now, zone, target.Format) ?? "—"
                : "—";
        }

        void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(ClockElement.TimeZoneId)) {
                ResolveZone(target.TimeZoneId);
                RenderTime(service.UtcNow);
            } else if (e.PropertyName == nameof(ClockElement.Format)) {
                RenderTime(service.UtcNow);
            }
        }

        ResolveZone(target.TimeZoneId);
        RenderTime(service.UtcNow);
        target.PropertyChanged += OnSettingsChanged;
        service.Tick += RenderTime;
        context.Lifetime.Register(() => {
            service.Tick -= RenderTime;
            target.PropertyChanged -= OnSettingsChanged;
        });

        return previewRow;
    }
}
