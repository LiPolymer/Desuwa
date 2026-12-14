using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.SystemStats;

public sealed class SystemStatsView : UserControl, IElementView<SystemStatsElement> {
    readonly StackPanel _root = new() { Spacing = 8 };
    readonly MetricRow _cpu = new("CPU");
    readonly MetricRow _memory = new("内存");
    readonly MetricRow _battery = new("电量");

    SystemStatsElement? _element;
    ElementContext? _context;
    SystemStatsService? _service;
    IDisposable? _foregroundBinding;
    bool _subscribed;

    public SystemStatsView() {
        _root.Children.Add(_cpu);
        _root.Children.Add(_memory);
        _root.Children.Add(_battery);
        Content = _root;
    }

    public void Mount(SystemStatsElement element, ElementContext context) {
        _service = context.Services.GetService(typeof(SystemStatsService)) as SystemStatsService
            ?? throw new InvalidOperationException("SystemStats requires the session SystemStatsService.");
        _element = element;
        _context = context;
        _foregroundBinding = this.Bind(ForegroundProperty, this.GetResourceObservable("TextFillColorPrimaryBrush"));
        _cpu.BindStyle();
        _memory.BindStyle();
        _battery.BindStyle();
        element.PropertyChanged += OnSettingsChanged;
        context.PausedChanged += OnPausedChanged;
        UpdateSubscription();
        Render(_service.Current);
    }

    public void Unmount() {
        Unsubscribe();
        if (_context != null)
            _context.PausedChanged -= OnPausedChanged;
        if (_element != null)
            _element.PropertyChanged -= OnSettingsChanged;
        _cpu.Dispose();
        _memory.Dispose();
        _battery.Dispose();
        _foregroundBinding?.Dispose();
        _foregroundBinding = null;
        _element = null;
        _context = null;
        _service = null;
    }

    void OnPausedChanged(bool paused) => UpdateSubscription();

    void UpdateSubscription() {
        bool shouldSubscribe = _service != null && _context is { IsPaused: false };
        if (shouldSubscribe && !_subscribed) {
            _subscribed = true;
            _service!.Updated += Render;
            Render(_service.Current);
        } else if (!shouldSubscribe && _subscribed) {
            Unsubscribe();
        }
    }

    void Unsubscribe() {
        if (_subscribed && _service != null)
            _service.Updated -= Render;
        _subscribed = false;
    }

    void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) {
        if (_service != null)
            Render(_service.Current);
    }

    void Render(SystemStatsSnapshot snapshot) {
        if (_element is not { } element)
            return;

        _root.Orientation = element.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
        _root.Spacing = element.Horizontal ? 18 : 8;

        _cpu.IsVisible = element.ShowCpu;
        if (element.ShowCpu)
            _cpu.SetValue($"{snapshot.CpuPercent:0}%", snapshot.CpuPercent, element.ShowBars);

        _memory.IsVisible = element.ShowMemory;
        if (element.ShowMemory) {
            var detail = snapshot.TotalMemoryGb > 0
                ? $"{snapshot.MemoryPercent:0}% · {snapshot.UsedMemoryGb:0.0}/{snapshot.TotalMemoryGb:0.0} GB"
                : $"{snapshot.MemoryPercent:0}%";
            _memory.SetValue(detail, snapshot.MemoryPercent, element.ShowBars);
        }

        var showBat = element.ShowBattery && snapshot.BatteryPercent.HasValue;
        _battery.IsVisible = showBat;
        if (showBat) {
            var pct = snapshot.BatteryPercent!.Value;
            var label = snapshot.IsCharging ? $"{pct}% · 充电中" : $"{pct}%";
            _battery.SetValue(label, pct, element.ShowBars);
        }
        _context?.InvalidatePresentation();
    }

    sealed class MetricRow : StackPanel, IDisposable {
        readonly TextBlock _label;
        readonly TextBlock _value = new() { HorizontalAlignment = HorizontalAlignment.Right };
        readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Height = 5, MinWidth = 140 };
        IDisposable? _labelStyle;
        IDisposable? _valueStyle;

        public MetricRow(string title) {
            Spacing = 4;
            MinWidth = 148;
            _label = new TextBlock { Text = title, Opacity = 0.8 };
            var header = new Avalonia.Controls.Grid {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12,
                Children = { _label, _value }
            };
            Avalonia.Controls.Grid.SetColumn(_value, 1);
            Children.Add(header);
            Children.Add(_bar);
        }

        public void BindStyle() {
            _labelStyle = TextStyle.Bind(_label, defaultFontSize: 13);
            _valueStyle = TextStyle.Bind(_value, defaultFontSize: 13, defaultFontWeight: FontWeight.SemiBold);
        }

        public void SetValue(string text, double percent, bool showBar) {
            _value.Text = text;
            _bar.Value = Math.Clamp(percent, 0, 100);
            _bar.IsVisible = showBar;
        }

        public void Dispose() {
            _labelStyle?.Dispose();
            _valueStyle?.Dispose();
            _labelStyle = null;
            _valueStyle = null;
        }
    }
}
