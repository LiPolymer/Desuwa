using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Editor;

/// <summary>
/// Compact creator-facing geometry and composition readout shown under <see cref="IExperienceSettings.PowerMode"/>:
/// live rendered size (DIP + physical pixels), position, and icon-badged modifier/driver counts.
/// </summary>
internal sealed class ElementGeometryBar : Border, IDisposable {
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    readonly EditorWorkspace _workspace;
    readonly Element _element;
    readonly IExperienceSettings? _experience;
    readonly TextBlock _sizeText;
    readonly TextBlock _posText;
    readonly StackPanel _modBadge;
    readonly TextBlock _modText;
    readonly StackPanel _driverBadge;
    readonly TextBlock _driverText;
    readonly DispatcherTimer _timer;
    bool _disposed;

    internal ElementGeometryBar(EditorWorkspace workspace, Element element, IExperienceSettings? experience) {
        _workspace = workspace;
        _element = element;
        _experience = experience;

        CornerRadius = new CornerRadius(5);
        Padding = new Thickness(8, 5);
        Bind(BackgroundProperty, this.GetResourceObservable("SubtleFillColorSecondaryBrush"));

        _sizeText = new TextBlock { FontFamily = Mono, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        _sizeText.Bind(TextBlock.ForegroundProperty, _sizeText.GetResourceObservable("TextFillColorPrimaryBrush"));

        _posText = new TextBlock { FontFamily = Mono, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        _posText.Bind(TextBlock.ForegroundProperty, _posText.GetResourceObservable("TextFillColorSecondaryBrush"));

        (_modBadge, _modText) = MakeMetric(Icon.Layer, "修饰器（启用 / 总计）");
        (_driverBadge, _driverText) = MakeMetric(Icon.MathFormula, "已绑定驱动槽");

        var metaRow = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 10,
            Children = { _posText, _modBadge, _driverBadge }
        };
        Grid.SetColumn(_modBadge, 1);
        Grid.SetColumn(_driverBadge, 2);

        Child = new StackPanel { Spacing = 3, Children = { _sizeText, metaRow } };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Refresh();

        if (_experience != null)
            _experience.PropertyChanged += OnExperienceChanged;

        SyncVisibility();
    }

    static (StackPanel Panel, TextBlock Value) MakeMetric(Icon icon, string tooltip) {
        var glyph = new FluentIcon { Icon = icon, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(FluentIcon.ForegroundProperty, glyph.GetResourceObservable("TextFillColorSecondaryBrush"));
        var value = new TextBlock { FontFamily = Mono, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        value.Bind(TextBlock.ForegroundProperty, value.GetResourceObservable("TextFillColorSecondaryBrush"));
        var panel = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { glyph, value }
        };
        ToolTip.SetTip(panel, tooltip);
        AutomationProperties.SetName(panel, tooltip);
        return (panel, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        SyncVisibility();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    void OnExperienceChanged(object? sender, PropertyChangedEventArgs e) {
        if (!_disposed && e.PropertyName is null or "" or nameof(IExperienceSettings.PowerMode))
            SyncVisibility();
    }

    void SyncVisibility() {
        bool show = !_disposed && _experience?.PowerMode == true;
        IsVisible = show;
        if (show) {
            Refresh();
            if (!_timer.IsEnabled)
                _timer.Start();
        } else {
            _timer.Stop();
        }
    }

    internal void Refresh() {
        if (_disposed || !IsVisible)
            return;

        var host = _workspace.ActiveLayer.SelectedHosts.FirstOrDefault(h => ReferenceEquals(h.Context.Element, _element));
        if (host != null) {
            var bounds = host.Bounds;
            double scale = TopLevel.GetTopLevel(host)?.RenderScaling ?? 1.0;
            string dip = $"{bounds.Width:0.#} × {bounds.Height:0.#} DIP";
            if (Math.Abs(scale - 1.0) > 0.01) {
                int pxW = (int)Math.Round(bounds.Width * scale);
                int pxH = (int)Math.Round(bounds.Height * scale);
                _sizeText.Text = $"{dip}  ({pxW} × {pxH} px · {Math.Round(scale * 100):0}%)";
            } else {
                _sizeText.Text = dip;
            }
            _posText.Text = $"X {bounds.X:0.#}  Y {bounds.Y:0.#}";
        } else {
            _sizeText.Text = "未渲染（已停用或不可见）";
            _posText.Text = "—";
        }

        int totalMods = _element.Modifiers.Count;
        int activeMods = _element.Modifiers.Count(static m => m.IsEnabled);
        int driverSlots = CountBoundDriverSlots(_element);

        _modText.Text = activeMods == totalMods ? totalMods.ToString() : $"{activeMods}/{totalMods}";
        _modBadge.Opacity = totalMods > 0 ? 1.0 : 0.45;
        ToolTip.SetTip(_modBadge, totalMods == 0 ? "无修饰器" : $"修饰器：已启用 {activeMods} / 共 {totalMods}");

        _driverText.Text = driverSlots.ToString();
        _driverBadge.Opacity = driverSlots > 0 ? 1.0 : 0.45;
        ToolTip.SetTip(_driverBadge, driverSlots == 0 ? "无已绑定驱动槽" : $"已绑定驱动槽：{driverSlots}");
    }

    internal static string FormatCompositionSummary(Element element) {
        int totalMods = element.Modifiers.Count;
        int activeMods = element.Modifiers.Count(static m => m.IsEnabled);
        int driverSlots = CountBoundDriverSlots(element);
        string mods = totalMods == 0 ? "无修饰器" : activeMods == totalMods ? $"修饰器 {totalMods}" : $"修饰器 {activeMods}/{totalMods}";
        string drivers = driverSlots == 0 ? "无驱动" : $"驱动槽 {driverSlots}";
        return $"{mods}  ·  {drivers}";
    }

    static int CountBoundDriverSlots(Element element) {
        int count = element.Drivers.Count;
        foreach (var mod in element.Modifiers)
            count += mod.Drivers.Count;
        return count;
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        if (_experience != null)
            _experience.PropertyChanged -= OnExperienceChanged;
    }
}
