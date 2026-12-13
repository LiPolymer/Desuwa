using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.SystemStats;

public sealed class SystemStatsInspector : UserControl, IInspector<SystemStatsElement> {
    readonly CheckBox _cpu = new() { Content = "显示 CPU 占用" };
    readonly CheckBox _memory = new() { Content = "显示内存占用" };
    readonly CheckBox _battery = new() { Content = "显示电池电量（若设备有电池）" };
    readonly CheckBox _bars = new() { Content = "显示进度条" };
    readonly CheckBox _horizontal = new() { Content = "横向排列" };
    SystemStatsElement? _target;
    bool _refreshing;

    SystemStatsElement? Editing => _refreshing ? null : _target;

    public SystemStatsInspector() {
        _cpu.IsCheckedChanged += (_, _) => {
            if (Editing is { } t) t.ShowCpu = _cpu.IsChecked == true;
        };
        _memory.IsCheckedChanged += (_, _) => {
            if (Editing is { } t) t.ShowMemory = _memory.IsChecked == true;
        };
        _battery.IsCheckedChanged += (_, _) => {
            if (Editing is { } t) t.ShowBattery = _battery.IsChecked == true;
        };
        _bars.IsCheckedChanged += (_, _) => {
            if (Editing is { } t) t.ShowBars = _bars.IsChecked == true;
        };
        _horizontal.IsCheckedChanged += (_, _) => {
            if (Editing is { } t) t.Horizontal = _horizontal.IsChecked == true;
        };
        Content = new StackPanel {
            Spacing = 6,
            Children = { _cpu, _memory, _battery, _bars, _horizontal }
        };
    }

    public void Mount(SystemStatsElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((SystemStatsElement)sender!);

    void Refresh(SystemStatsElement target) {
        _refreshing = true;
        try {
            _cpu.IsChecked = target.ShowCpu;
            _memory.IsChecked = target.ShowMemory;
            _battery.IsChecked = target.ShowBattery;
            _bars.IsChecked = target.ShowBars;
            _horizontal.IsChecked = target.Horizontal;
        } finally {
            _refreshing = false;
        }
    }
}
