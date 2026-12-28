using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Editor;

/// <summary>
/// Compact creator-facing geometry and composition readout shown under <see cref="IExperienceSettings.PowerMode"/>:
/// live rendered size (DIP + physical pixels), position, active modifier count, and bound driver count.
/// </summary>
internal sealed class ElementGeometryBar : Border, IDisposable {
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    readonly EditorWorkspace _workspace;
    readonly Element _element;
    readonly IExperienceSettings? _experience;
    readonly TextBlock _sizeText;
    readonly TextBlock _metaText;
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
        _metaText = new TextBlock { FontFamily = Mono, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.8 };
        _sizeText.Bind(TextBlock.ForegroundProperty, _sizeText.GetResourceObservable("TextFillColorPrimaryBrush"));
        _metaText.Bind(TextBlock.ForegroundProperty, _metaText.GetResourceObservable("TextFillColorSecondaryBrush"));

        Child = new StackPanel { Spacing = 2, Children = { _sizeText, _metaText } };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Refresh();

        if (_experience != null)
            _experience.PropertyChanged += OnExperienceChanged;

        SyncVisibility();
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
            string pos = $"X {bounds.X:0.#}  Y {bounds.Y:0.#}";
            _metaText.Text = $"{pos}  ·  {FormatCompositionSummary(_element)}";
        } else {
            _sizeText.Text = "未渲染（已停用或不可见）";
            _metaText.Text = FormatCompositionSummary(_element);
        }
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
