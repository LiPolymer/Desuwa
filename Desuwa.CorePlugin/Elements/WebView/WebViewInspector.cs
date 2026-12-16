using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.WebView;

public sealed class WebViewInspector : UserControl, IInspector<WebViewElement> {
    readonly TextBox _address = new() { PlaceholderText = "https://example.com", MinWidth = 0 };
    readonly Button _apply = new() { Content = "应用", HorizontalAlignment = HorizontalAlignment.Right };
    readonly TextBlock _error = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap,
        Text = "请输入不含用户名或密码的完整 HTTP 或 HTTPS 网址。" };
    WebViewElement? _target;

    public WebViewInspector() {
        AutomationProperties.SetName(_address, "网页地址");
        AutomationProperties.SetName(_apply, "应用网页地址");
        _address.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _address.TextChanged += (_, _) => _error.IsVisible = false;
        _apply.Click += (_, _) => Apply();
        Content = new StackPanel {
            Spacing = 6,
            Children = {
                new TextBlock { Text = "网页地址" },
                _address,
                _error,
                _apply
            }
        };
    }

    public void Mount(WebViewElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnTargetChanged;
        ResetDraft();
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnTargetChanged;
        _target = null;
        ResetDraft();
    }

    void OnTargetChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(WebViewElement.Address))
            ResetDraft();
    }

    void OnKeyDown(object? sender, KeyEventArgs e) {
        switch (e.Key) {
            case Key.Enter:
                Apply();
                e.Handled = true;
                break;
            case Key.Escape:
                if (_error.IsVisible || _address.Text != _target?.Address) {
                    ResetDraft();
                    e.Handled = true;
                }
                break;
        }
    }

    void Apply() {
        if (_target is not { } target)
            return;
        var text = (_address.Text ?? string.Empty).Trim();
        if (text.Length != 0 && WebViewElement.ParseAddress(text) is null) {
            _error.IsVisible = true;
            _address.Focus();
            return;
        }
        target.Address = text;
        ResetDraft();
    }

    void ResetDraft() {
        _address.Text = _target?.Address ?? string.Empty;
        _error.IsVisible = false;
    }
}
