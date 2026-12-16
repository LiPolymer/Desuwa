using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.WebView;

public sealed partial class WebViewView : UserControl, IElementView<WebViewElement> {
    readonly TextBlock _message = new() {
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 4,
        Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };
    WebViewElement? _element;
    ElementContext? _context;

    public WebViewView() => Content = new Border {
        Background = new SolidColorBrush(Color.FromArgb(160, 28, 30, 38)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
        BorderThickness = new Thickness(1), Padding = new Thickness(12), Child = _message
    };

    protected override Size MeasureOverride(Size availableSize) {
        base.MeasureOverride(availableSize);
        return new Size(Math.Min(480, availableSize.Width), Math.Min(270, availableSize.Height));
    }

    public void Mount(WebViewElement element, ElementContext context) {
        _element = element;
        _context = context;
        element.PropertyChanged += OnElementChanged;
        context.PurposeChanged += Refresh;
        context.PresentationChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        if (_element is not null)
            _element.PropertyChanged -= OnElementChanged;
        if (_context is not null) {
            _context.PurposeChanged -= Refresh;
            _context.PresentationChanged -= Refresh;
        }
        _element = null;
        _context = null;
        ClosePage();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        ClosePage();
        base.OnDetachedFromVisualTree(e);
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(WebViewElement.Address))
            Refresh();
    }

    void Refresh() {
        if (_element == null || _context == null)
            return;
        var address = WebViewElement.ParseAddress(_element.Address);
        if (address == null) {
            ShowPlaceholder(string.IsNullOrWhiteSpace(_element.Address) ? "网页 · 请设置网址" : "网页 · 网址无效");
            return;
        }

        // The native window cannot be overlaid by editor controls or captured
        // by the off-screen gallery. Those surfaces never navigate.
        if (_context.Purpose != ScenePurpose.Runtime) {
            ShowPlaceholder($"网页 · {address.Host}\n仅在桌面运行时加载");
            return;
        }
        if (VisualRoot == null || !_context.IsPresenting) {
            ShowPlaceholder($"网页 · {address.Host}\n等待桌面显示");
            return;
        }

#if WINDOWS
        if (OperatingSystem.IsWindows() && TopLevel.GetTopLevel(this) is Window window &&
            window.TryGetPlatformHandle() is { Handle: not 0 } handle) {
            ShowPage(address, window, handle.Handle);
            return;
        }
#endif
        ShowPlaceholder($"网页 · {address.Host}\n此环境不支持 WebView2");
    }

    void ShowPlaceholder(string text) {
        ClosePage();
        _message.Text = text;
    }

    partial void ClosePage();
}
