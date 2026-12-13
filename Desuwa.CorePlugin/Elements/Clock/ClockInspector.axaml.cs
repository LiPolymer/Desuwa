using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Clock;

public partial class ClockInspector : UserControl, IInspector<ClockElement> {
    static readonly TimeZoneInfo[] Zones = [TimeZoneInfo.Local,
        .. TimeZoneInfo.GetSystemTimeZones().Where(zone => zone.Id != TimeZoneInfo.Local.Id)];
    static readonly string[] ZoneNames = Zones.Select((zone, index) =>
        index == 0 ? $"本地时区 · {zone.DisplayName}" : zone.DisplayName).ToArray();

    ClockService? _service;
    ClockElement? _element;
    TimeZoneInfo? _zone;
    string? _previewFormat;

    public ClockInspector() {
        InitializeComponent();
        ZoneBox.ItemsSource = ZoneNames;
    }

    public void Mount(ClockElement target, InspectorContext context) {
        _service = context.Services.GetService(typeof(ClockService)) as ClockService
            ?? throw new InvalidOperationException("A clock requires the session clock service.");
        _element = target;
        SelectZone(target.TimeZoneId);
        FormatBox.Text = target.Format;
        ShowFormat(target.Format);
        FormatBox.TextChanging += OnFormatChanging;
        FormatBox.KeyDown += OnFormatKeyDown;
        ZoneBox.SelectionChanged += OnZoneChanged;
        target.PropertyChanged += OnSettingsChanged;
        _service.Tick += RenderTime;
    }

    void SelectZone(string id) {
        var index = Array.FindIndex(Zones, zone => zone.Id == id);
        ZoneBox.SelectedIndex = index;
        if (index >= 0)
            _zone = Zones[index];
        else
            TimeZoneInfo.TryFindSystemTimeZoneById(id, out _zone);
    }

    void OnZoneChanged(object? sender, SelectionChangedEventArgs e) {
        var index = ZoneBox.SelectedIndex;
        if (_element is not null && index >= 0 && _element.TimeZoneId != Zones[index].Id)
            _element.TimeZoneId = Zones[index].Id;
    }

    void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null || _service is null)
            return;
        if (e.PropertyName == nameof(ClockElement.TimeZoneId)) {
            SelectZone(_element.TimeZoneId);
            RenderTime(_service.UtcNow);
        } else if (e.PropertyName == nameof(ClockElement.Format) && _element.Format != _previewFormat) {
            FormatBox.Text = _element.Format;
            ShowFormat(_element.Format);
        }
    }

    void OnFormatChanging(object? sender, TextChangingEventArgs e) {
        var draft = FormatBox.Text ?? string.Empty;
        if (draft == _element!.Format) {
            FormatError.IsVisible = _previewFormat is null;
            return;
        }
        if (ShowFormat(draft))
            _element.Format = draft;
    }

    bool ShowFormat(string format) {
        var text = ClockElement.FormatTime(_service!.UtcNow, _zone ?? TimeZoneInfo.Utc, format);
        FormatError.IsVisible = text is null;
        // Keep ticking with the committed format while the user repairs an invalid draft.
        if (text is null && format != _element!.Format)
            return false;
        _previewFormat = text is null ? null : format;
        PreviewText.Text = _zone is null ? "—" : text ?? "—";
        return text is not null;
    }

    void OnFormatKeyDown(object? sender, KeyEventArgs e) {
        if (e.Key != Key.Escape || !FormatError.IsVisible || FormatBox.Text == _element!.Format)
            return;
        FormatBox.Text = _element.Format;
        e.Handled = true;
    }

    void RenderTime(DateTimeOffset now) {
        if (_element is null)
            return;
        PreviewText.Text = _previewFormat is not null && _zone is not null
            ? ClockElement.FormatTime(now, _zone, _previewFormat) ?? "—"
            : "—";
    }

    public void Unmount() {
        if (_service is not null)
            _service.Tick -= RenderTime;
        if (_element is not null)
            _element.PropertyChanged -= OnSettingsChanged;
        FormatBox.TextChanging -= OnFormatChanging;
        FormatBox.KeyDown -= OnFormatKeyDown;
        ZoneBox.SelectionChanged -= OnZoneChanged;
        _element = null;
        _service = null;
        _zone = null;
        _previewFormat = null;
    }
}
