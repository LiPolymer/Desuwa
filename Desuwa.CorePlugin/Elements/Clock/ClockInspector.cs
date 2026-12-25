using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Clock;

internal static class ClockInspector {
    static readonly TimeZoneInfo[] Zones = [TimeZoneInfo.Local,
        .. TimeZoneInfo.GetSystemTimeZones().Where(zone => zone.Id != TimeZoneInfo.Local.Id)];
    static readonly string[] ZoneNames = Zones.Select((zone, index) =>
        index == 0 ? $"本地时区 · {zone.DisplayName}" : zone.DisplayName).ToArray();

    internal static Control BuildFormatEditor(ClockElement target, InspectorContext context) {
        var service = context.Services.Require<ClockService>();
        TimeZoneInfo? zone = null;
        string? previewFormat = null;

        var formatBox = new TextBox { PlaceholderText = "HH:mm:ss", Text = target.Format };
        AutomationProperties.SetName(formatBox, "时间格式");
        var driverField = new DriverField(ClockElement.FormatField.Id, formatBox);

        var formatError = new TextBlock {
            IsVisible = false,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            Text = "请输入有效的时间格式，例如 HH:mm:ss。按 Esc 还原。"
        };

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

        var zoneBox = new ComboBox {
            ItemsSource = ZoneNames,
            PlaceholderText = "时区不可用",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            SelectionBoxItemTemplate = new FuncDataTemplate<string>(static (name, _) =>
                new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis })
        };
        AutomationProperties.SetName(zoneBox, "时区");
        FieldHost.Identify(zoneBox, target, ClockElement.ZoneField.Id);

        void SelectZone(string id) {
            var index = Array.FindIndex(Zones, z => z.Id == id);
            zoneBox.SelectedIndex = index;
            if (index >= 0)
                zone = Zones[index];
            else
                TimeZoneInfo.TryFindSystemTimeZoneById(id, out zone);
        }

        void RenderTime(DateTimeOffset now) {
            previewText.Text = previewFormat is not null && zone is not null
                ? ClockElement.FormatTime(now, zone, previewFormat) ?? "—"
                : "—";
        }

        bool ShowFormat(string format) {
            var text = ClockElement.FormatTime(service.UtcNow, zone ?? TimeZoneInfo.Utc, format);
            formatError.IsVisible = text is null;
            if (text is null && format != target.Format)
                return false;
            previewFormat = text is null ? null : format;
            previewText.Text = zone is null ? "—" : text ?? "—";
            return text is not null;
        }

        formatBox.TextChanging += (_, _) => {
            var draft = formatBox.Text ?? string.Empty;
            if (draft == target.Format) {
                formatError.IsVisible = previewFormat is null;
                return;
            }
            if (ShowFormat(draft))
                target.Format = draft;
        };
        formatBox.KeyDown += (_, e) => {
            if (e.Key != Key.Escape || !formatError.IsVisible || formatBox.Text == target.Format)
                return;
            formatBox.Text = target.Format;
            e.Handled = true;
        };
        zoneBox.SelectionChanged += (_, _) => {
            var index = zoneBox.SelectedIndex;
            if (index >= 0 && target.TimeZoneId != Zones[index].Id)
                target.TimeZoneId = Zones[index].Id;
        };
        void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(ClockElement.TimeZoneId)) {
                SelectZone(target.TimeZoneId);
                RenderTime(service.UtcNow);
            } else if (e.PropertyName == nameof(ClockElement.Format) && target.Format != previewFormat) {
                formatBox.Text = target.Format;
                ShowFormat(target.Format);
            }
        }

        SelectZone(target.TimeZoneId);
        ShowFormat(target.Format);
        target.PropertyChanged += OnSettingsChanged;
        service.Tick += RenderTime;
        context.Lifetime.Register(() => {
            service.Tick -= RenderTime;
            target.PropertyChanged -= OnSettingsChanged;
        });

        return new StackPanel {
            Spacing = 10,
            Children = {
                new StackPanel {
                    Spacing = 4,
                    Children = {
                        new TextBlock { Text = "时间格式" },
                        driverField,
                        formatError,
                        previewRow
                    }
                },
                new StackPanel {
                    Spacing = 4,
                    Children = {
                        new TextBlock { Text = "时区" },
                        zoneBox
                    }
                }
            }
        };
    }
}
