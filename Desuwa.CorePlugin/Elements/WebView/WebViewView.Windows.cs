#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Web.WebView2.Core;

namespace Desuwa.CorePlugin.Elements.WebView;

public sealed partial class WebViewView {
    // Windows HWND/physical-bounds approach adapted from the MIT
    // BeyondDimension/Avalonia.WebView2 project; see docs/Desuwa-WebView.md.
    sealed class Page(Uri address, Window window, nint hwnd) {
        internal Uri Address { get; } = address;
        internal Window Window { get; } = window;
        internal nint Hwnd { get; } = hwnd;
        internal CoreWebView2Controller? Controller;
        internal bool Ready;
    }

    Page? _page;
    Uri? _failedAddress;

    void ShowPage(Uri address, Window window, nint hwnd) {
        if (_page?.Address == address || _failedAddress == address)
            return;
        ClosePage();
        var page = _page = new(address, window, hwnd);
        _message.Text = $"网页 · {address.Host}\n正在加载…";
        window.LayoutUpdated += OnWindowLayout;
        window.PositionChanged += OnWindowMoved;
        _ = StartPageAsync(page);
    }

    async Task StartPageAsync(Page page) {
        try {
            // An app-owned, InPrivate profile. No browser login/profile sharing.
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Desuwa", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions {
                AllowSingleSignOnUsingOSPrimaryAccount = false
            });
            if (_page != page)
                return;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            var controller = await env.CreateCoreWebView2ControllerAsync(page.Hwnd, options);
            if (_page != page) {
                controller.Close();
                return;
            }
            page.Controller = controller;
            controller.IsVisible = false;
            controller.AllowExternalDrop = false;
            UpdatePlacement(page);

            var core = controller.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.IsMuted = true;
            core.NavigationStarting += OnNavigation;
            core.FrameNavigationStarting += OnNavigation;
            core.NewWindowRequested += static (_, e) => e.Handled = true;
            core.DownloadStarting += static (_, e) => { e.Handled = true; e.Cancel = true; };
            core.PermissionRequested += static (_, e) => { e.SavesInProfile = false; e.State = CoreWebView2PermissionState.Deny; };
            core.BasicAuthenticationRequested += static (_, e) => e.Cancel = true;
            core.LaunchingExternalUriScheme += static (_, e) => e.Cancel = true;
            core.NavigationCompleted += (_, e) => {
                if (_page != page)
                    return;
                if (e.IsSuccess) {
                    page.Ready = true;
                    UpdatePlacement(page);
                } else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) {
                    QueueFailure(page, "网页未能加载");
                }
            };
            core.ProcessFailed += (_, _) => QueueFailure(page, "网页进程已停止");
            core.Navigate(page.Address.AbsoluteUri);
        } catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or
            InvalidOperationException or UnauthorizedAccessException or IOException or
            DllNotFoundException or BadImageFormatException or NotSupportedException) {
            if (_page == page) {
                Trace.TraceWarning("WebView2 initialization failed: {0} (0x{1:X8})", ex.GetType().Name, ex.HResult);
                Fail(page, "WebView2 不可用，请检查 Edge WebView2 Runtime");
            }
        }
    }

    void OnWindowLayout(object? sender, EventArgs e) {
        if (_page is { } page)
            UpdatePlacement(page);
    }

    void OnWindowMoved(object? sender, PixelPointEventArgs e) {
        if (_page is { } page) {
            page.Controller?.NotifyParentWindowPositionChanged();
            UpdatePlacement(page);
        }
    }

    void UpdatePlacement(Page page) {
        if (page.Controller is not { } controller)
            return;
        var transform = this.TransformToVisual(page.Window);
        if (!IsEffectivelyVisible || transform is not { } matrix || Math.Abs(matrix.M12) > .0001 ||
            Math.Abs(matrix.M21) > .0001 || matrix.M11 <= 0 || matrix.M22 <= 0) {
            controller.IsVisible = false;
            return;
        }
        var rect = new Avalonia.Rect(Bounds.Size).TransformToAABB(matrix);
        var scale = page.Window.RenderScaling;
        var bounds = System.Drawing.Rectangle.FromLTRB(
            (int)Math.Round(rect.X * scale), (int)Math.Round(rect.Y * scale),
            (int)Math.Round(rect.Right * scale), (int)Math.Round(rect.Bottom * scale));
        if (bounds.Width <= 0 || bounds.Height <= 0) {
            controller.IsVisible = false;
            return;
        }
        if (controller.Bounds != bounds)
            controller.Bounds = bounds;
        controller.IsVisible = page.Ready;
    }

    static void OnNavigation(object? sender, CoreWebView2NavigationStartingEventArgs e) =>
        e.Cancel = WebViewElement.ParseAddress(e.Uri) == null;

    void QueueFailure(Page page, string message) => Dispatcher.UIThread.Post(() => {
        if (_page == page)
            Fail(page, message);
    });

    void Fail(Page page, string message) {
        ClosePage();
        _failedAddress = page.Address;
        _message.Text = $"网页 · {page.Address.Host}\n{message}";
    }

    partial void ClosePage() {
        _failedAddress = null;
        if (_page is not { } page)
            return;
        _page = null;
        page.Window.LayoutUpdated -= OnWindowLayout;
        page.Window.PositionChanged -= OnWindowMoved;
        page.Controller?.Close();
    }
}
#endif
