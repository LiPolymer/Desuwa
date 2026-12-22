using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.Clock;

public partial class ClockView : UserControl, IElementView<ClockElement> {
    static readonly FontFamily DefaultFont = new("Consolas");
    ClockService? _service;
    ClockElement? _element;
    IDriverValues? _drivers;
    TimeZoneInfo? _zone;
    IDisposable? _textStyle;
    bool _invalidFormat;

    public ClockView() => InitializeComponent();

    public void Mount(ClockElement element, ElementContext context) {
        _service = context.Services.GetService(typeof(ClockService)) as ClockService
            ?? throw new InvalidOperationException("A clock requires the session clock service.");
        _element = element;
        _invalidFormat = false;
        _textStyle = TextStyle.Bind(TimeText, defaultFontFamily: DefaultFont, defaultFontSize: 44);
        TimeZoneInfo.TryFindSystemTimeZoneById(element.TimeZoneId, out _zone);
        element.PropertyChanged += OnSettingsChanged;
        _drivers = context.BindDrivers(values => {
            _drivers = values;
            _invalidFormat = false;
            if (_service != null)
                RenderTime(_service.UtcNow);
        });
        if (context.Purpose != ScenePurpose.Thumbnail)
            _service.Tick += RenderTime;
        RenderTime(_service.UtcNow);
    }

    void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null || _service is null)
            return;
        if (e.PropertyName == nameof(ClockElement.TimeZoneId))
            TimeZoneInfo.TryFindSystemTimeZoneById(_element.TimeZoneId, out _zone);
        else if (e.PropertyName == nameof(ClockElement.Format))
            _invalidFormat = false;
        else
            return;
        RenderTime(_service.UtcNow);
    }

    void RenderTime(DateTimeOffset now) {
        if (_element is null || _invalidFormat)
            return;
        if (_zone is null) {
            TimeText.Text = "—";
            return;
        }
        var format = _drivers?.Get(ClockElement.FormatField, _element.Format) ?? _element.Format;
        var time = ClockElement.FormatTime(now, _zone, format)
                   ?? (format != _element.Format ? ClockElement.FormatTime(now, _zone, _element.Format) : null);
        _invalidFormat = time is null;
        var text = time ?? "—";
        if (TimeText.Text != text) {
            TimeText.Text = text;
            ElementHost.GetContext(this)?.InvalidatePresentation();
        }
    }

    public void Unmount() {
        _textStyle?.Dispose();
        _textStyle = null;
        if (_service is not null)
            _service.Tick -= RenderTime;
        if (_element is not null)
            _element.PropertyChanged -= OnSettingsChanged;
        _element = null;
        _drivers = null;
        _service = null;
        _zone = null;
    }
}
