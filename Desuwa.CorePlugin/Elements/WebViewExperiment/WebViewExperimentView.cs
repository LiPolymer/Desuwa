using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.WebViewExperiment;

public sealed class WebViewExperimentElement : Element;

public sealed class WebViewExperimentView : UserControl, IElementView<WebViewExperimentElement> {
    // The official adapter currently injects its own message helper and does
    // not expose the full WebView2 security policy. No authorable URL or HTML
    // is accepted by this composition fixture, and no message handlers exist.
    const string Sample = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
        <title>Desuwa WebView composition fixture</title>
        <style>
        html { color-scheme: dark; background: #103a49; font: 18px system-ui; color: #fff; }
        body { margin: 0; min-height: 100vh; display: grid; place-content: center;
          background: repeating-linear-gradient(135deg,#103a49 0 17px,#17606b 17px 34px); }
        main { background: #111d30; padding: 16px 28px; border-radius: 12px; text-align: center; }
        i { display: inline-block; width: 12px; height: 12px; background: #ffb54a; border-radius: 50%;
          animation: pulse 1.5s ease-in-out infinite alternate; }
        @keyframes pulse { to { transform: scale(.45); opacity: .45 } }
        small { display:block; margin-top:8px; }
        </style></head>
        <body><main><i></i> WebView2 Offscreen <small>Offline test card</small></main></body></html>
        """;

    readonly Grid _layers = new();
    readonly TextBlock _label = new() {
        Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };
    readonly Border _status;
    ElementContext? _context;
    NativeWebView? _browser;
    bool _failed;

    public WebViewExperimentView() {
        _status = new Border {
            Child = _label, Padding = new Thickness(12),
            Background = new SolidColorBrush(Color.FromRgb(21, 52, 62))
        };
        _layers.Children.Add(_status);
        Content = _layers;
    }

    protected override Size MeasureOverride(Size availableSize) {
        base.MeasureOverride(availableSize);
        return new(Math.Min(400, availableSize.Width), Math.Min(240, availableSize.Height));
    }

    public void Mount(WebViewExperimentElement element, ElementContext context) {
        _context = context;
        context.PurposeChanged += Refresh;
        context.PresentationChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        if (_context is { } context) {
            context.PurposeChanged -= Refresh;
            context.PresentationChanged -= Refresh;
        }
        _context = null;
        Stop();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        Stop();
        base.OnDetachedFromVisualTree(e);
    }

    void Refresh() {
        if (_context is not { } context)
            return;
        if (context.Purpose != ScenePurpose.Runtime) {
            Placeholder("网页合成实验\n离开编辑器后显示内置测试卡");
        } else if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) {
            Placeholder("网页合成实验\n需要 Windows 10 1809 或更新版本");
        } else if (VisualRoot == null || !context.IsPresenting) {
            Placeholder("网页合成实验\n等待桌面显示");
        } else if (_browser == null && !_failed) {
            Start();
        }
    }

    void Start() {
        _label.Text = "网页合成实验\n正在启动离屏 WebView2…";
        var browser = _browser = new NativeWebView {
            AdapterPreference = [WebViewAdapterType.WebView2],
            IsHitTestVisible = false,
            Focusable = false
        };
        browser.EnvironmentRequested += (_, args) => {
            if (args is not WindowsWebView2EnvironmentRequestedEventArgs edge)
                return;
            edge.ExperimentalOffscreen = true;
            edge.EnableDevTools = false;
            edge.IsInPrivateModeEnabled = true;
            edge.AllowSingleSignOnUsingOSPrimaryAccount = false;
            edge.UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Desuwa", "WebView2OffscreenExperiment");
        };
        browser.NavigationStarted += (_, args) =>
            args.Cancel = args.Request?.AbsoluteUri != "about:blank";
        browser.NewWindowRequested += (_, args) => args.Handled = true;
        browser.AdapterCreated += (_, args) => {
            if (_browser != browser)
                return;
            if (args.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle { HandleDescriptor: "Windows.UI.Composition.ContainerVisual" }) {
                FailLater(browser, "未获得离屏 WebView2，未加载内容。");
                return;
            }
            browser.NavigateToString(Sample);
        };
        browser.NavigationCompleted += (_, args) => {
            if (_browser != browser)
                return;
            if (args.IsSuccess)
                _status.IsVisible = false;
            else
                FailLater(browser, "内置测试卡未能加载。");
        };
        browser.ProcessTerminated += (_, _) => FailLater(browser, "网页进程已停止。");
        browser.PropertyChanged += (_, args) => {
            if (args.Property == NativeWebView.AdapterInfoProperty &&
                browser.AdapterInfo is DetailedWebViewAdapterInfo { UnavailableReason: not null }) {
                FailLater(browser, "无法启动离屏 WebView2，请检查 Evergreen Runtime。");
            }
        };
        _layers.Children.Add(browser);
    }

    void FailLater(NativeWebView browser, string message) => Dispatcher.UIThread.Post(() => {
        if (_browser == browser) {
            Placeholder($"网页合成实验\n{message}");
            _failed = true;
        }
    });

    void Placeholder(string text) {
        Stop();
        _label.Text = text;
    }

    void Stop() {
        _failed = false;
        if (_browser is { } browser) {
            _browser = null;
            _layers.Children.Remove(browser); // The official host disposes its detached adapter.
        }
        _status.IsVisible = true;
    }
}
