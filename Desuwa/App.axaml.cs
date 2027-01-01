using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using Desuwa.ViewModels;
using Desuwa.Views;
using FluentAvalonia.UI.Controls;
using BuiltInPlugin = Desuwa.CorePlugin.CorePlugin;

namespace Desuwa;

public partial class App : Application {
    DesktopService? _displays;
    Window? _mainWindow;
    bool _exiting;
    bool _crashWindowOpen;
    bool _restartAfterExit;
    bool _noticeShowing;
    internal ILoggerFactory LoggerFactory { get; }
    internal RollingFileLoggerProvider FileLogProvider { get; }
    readonly ILogger _log;
    internal PluginLoader Plugins { get; }

    IExperienceSettings? _experience;

    public App() {
#if DEBUG
        LoggerFactory = AppLogging.CreateFactory(CrashReporter.LogDirectory, LogLevel.Debug, out var fileProvider);
#else
        LoggerFactory = AppLogging.CreateFactory(CrashReporter.LogDirectory, LogLevel.Debug, out var fileProvider,
            debugEnabled: () => _experience?.DevMode == true);
#endif
        FileLogProvider = fileProvider;
        AppLogging.SetGlobalFactory(LoggerFactory);
        _log = LoggerFactory.CreateLogger("App");
        CrashReporter.Logger = LoggerFactory.CreateLogger("CrashReporter");
        Plugins = new PluginLoader(AppSettings.PluginDataDirectory, LoggerFactory);
    }

    internal static void LoadBuiltIns(PluginLoader loader) {
        loader.Load(new BuiltInPlugin(), new PluginManifest {
            Id = "desuwa.core",
            Name = "Desuwa 核心组件库",
            Version = PluginApiVersion.Current.ToString(),
            Author = "Desuwa",
            Description = "提供内置壁纸组件、视觉修饰器、信号驱动、布局容器与媒体素材能力。",
            InlineReadme = ReadBuiltInReadme("desuwa.core")
        });
        loader.Load(new DesuwaFrameworkPlugin(), new PluginManifest {
            Id = DesuwaFrameworkPlugin.PluginId,
            Name = "Desuwa 框架",
            Version = PluginApiVersion.Current.ToString(),
            Author = "Desuwa",
            Description = "提供预置与模板系统，以及插件缺失时的无损内容兼容与占位能力。",
            InlineReadme = ReadBuiltInReadme(DesuwaFrameworkPlugin.PluginId)
        });
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    void RegisterBuiltIns(IExperienceSettings experience) {
        LoadBuiltIns(Plugins);
        Plugins.Load(new HostShellPlugin(LoggerFactory, experience), new PluginManifest {
            Id = HostShellPlugin.PluginId,
            Name = "Desuwa 主界面",
            Version = PluginApiVersion.Current.ToString(),
            Author = "Desuwa",
            Description = "注册壁纸库、素材库、插件管理、运行诊断与设置等主窗口导航页面。",
            InlineReadme = ReadBuiltInReadme(HostShellPlugin.PluginId)
        });
    }

    internal static IReadOnlyList<string> ParseExternalPluginDirectories(IReadOnlyList<string> args) {
        var dirs = new List<string>();
        for (int i = 0; i < args.Count; i++) {
            var arg = args[i];
            if (arg.Equals("--extPlugDir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) {
                var next = args[++i].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(next))
                    dirs.Add(next);
            } else if (arg.StartsWith("--extPlugDir=", StringComparison.OrdinalIgnoreCase)) {
                var val = arg["--extPlugDir=".Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(val))
                    dirs.Add(val);
            }
        }
        return dirs;
    }

    static string? ReadBuiltInReadme(string pluginId) {
        var resourceName = $"Desuwa.Assets.PluginReadmes.{pluginId}.md";
        using var stream = typeof(App).Assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
            return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            if (CrashReporter.TryGetReportPath(desktop.Args ?? [], out var reportPath))
                ShowCrashReport(desktop, reportPath);
            else {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Dispatcher.UIThread.Post(() => _ = StartDesktopAsync(desktop));
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    async System.Threading.Tasks.Task StartDesktopAsync(IClassicDesktopStyleApplicationLifetime desktop) {
        ServiceContainer? appServices = null;
        IDisposable? hostedServices = null;
        bool exitRegistered = false;
        try {
            _log.LogInformation("Desuwa {Version} starting on {Os} ({Arch}).",
                Telemetry.Version,
                Environment.OSVersion.VersionString,
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
            var settings = AppSettings.Load();
            _experience = settings.Experience;
            var startup = new PluginStartup(AppSettings.DefaultDirectory, Plugins, settings, desktop.Args ?? []);
            desktop.Exit += (_, _) => startup.Dispose();
            var mode = await startup.DecideAsync();
            if (mode == PluginBootMode.Busy) {
                _log.LogWarning("Another Desuwa instance holds the startup lock; aborting startup.");
                if (!startup.Silent) await new PluginRecoveryWindow(null).ChooseAsync();
                desktop.Shutdown();
                return;
            }
            if (mode == PluginBootMode.Prompt) mode = await new PluginRecoveryWindow(startup.Previous).ChooseAsync();
            if (mode == PluginBootMode.Exit) {
                _log.LogInformation("User chose to exit from plugin recovery prompt.");
                desktop.Shutdown();
                return;
            }
            CrashReporter.PluginProgress = () => startup.Progress;
            RegisterBuiltIns(_experience);
            startup.Start(mode);
            var library = new SceneLibrary(AppSettings.DefaultDirectory, Plugins.Registry);

            var main = new MainWindow();
            InterfaceMotion.Bind(main, settings.Experience);
            _mainWindow = main;
            var assets = new AssetServices(new AssetLibrary(AppSettings.DefaultDirectory, Plugins.Registry), Plugins.Registry);
            appServices = Plugins.Registry.CreateServiceScope(ServiceScope.Application, assets);
            hostedServices = Plugins.Registry.StartHostedServices(appServices, LoggerFactory);
            var displays = new DesktopService(main, library, appServices, settings);
            _displays = displays;
            var model = new MainViewModel(displays, library, assets, Plugins, settings, main, RequestExit, RequestRestart, startup, FileLogProvider);
            main.DataContext = model;
            startup.Stage("Navigation");
            main.InitializePages(Plugins.Registry, appServices);
            if (startup.SafeMode) main.NavigateTo(HostShellPlugin.PluginsPageId);
            Dispatcher.UIThread.UnhandledException += OnUiThreadException;
#if !DEBUG
            main.Opened += async (_, _) => await ShowTelemetryNoticeAsync(main, settings);
#endif
            main.Closing += (_, e) => {
                if (e.CloseReason == WindowCloseReason.WindowClosing) {
                    e.Cancel = true;
                    main.Hide();
                    _log.LogDebug("Main window hidden to tray.");
                }
            };

            desktop.ShutdownRequested += (_, e) => {
                if (!_exiting && (!displays.CloseEditor() || !displays.FlushAll())) {
                    e.Cancel = true;
                    _log.LogWarning("Shutdown paused: unsaved scenes or open editor.");
                    ShowMainWindowInternal(showGallery: true);
                }
            };
            desktop.Exit += (_, _) => {
                _log.LogInformation("Desuwa exiting (restart={Restart}).", _restartAfterExit);
                model.Gallery.Dispose();
                model.Plugins.Dispose();
                model.Diagnostics.Logs.Dispose();
                displays.Dispose();
                hostedServices?.Dispose();
                appServices?.Dispose();
                Telemetry.Shutdown();
                if (_restartAfterExit)
                    CrashReporter.StartSelf(startup.RestartArguments);
            };
            exitRegistered = true;

            startup.Stage("Wallpaper");
            if (!startup.SafeMode && settings.AutoEnableWallpaper) {
                _log.LogInformation("Auto-enabling desktop wallpaper on startup.");
                displays.Enable();
            }
            if (!startup.Silent || startup.SafeMode) {
                desktop.MainWindow = main;
                main.Show();
            }
            await Dispatcher.UIThread.InvokeAsync(startup.CompleteBoot, DispatcherPriority.ApplicationIdle);
        } catch (Exception ex) {
            if (!exitRegistered) {
                try { hostedServices?.Dispose(); } catch { }
                try { appServices?.Dispose(); } catch { }
            }
            CrashReporter.Relaunch(CrashReporter.Capture(ex, "App.StartDesktop", fatal: true));
            desktop.Shutdown(1);
        }
    }

    // The process that died has already exited; this one only shows what it left behind.
    static async void ShowCrashReport(IClassicDesktopStyleApplicationLifetime desktop, string path) {
        desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
        var record = CrashReporter.Read(path) ?? new CrashRecord(Telemetry.Version, DateTimeOffset.Now,
            "unknown", true, null, "未知错误", "无法读取崩溃报告文件。", $"报告文件：{path}") { FilePath = path };
        var choice = await new CrashWindow().ShowAsync(record, recoverable: false, owner: null);
        if (choice == CrashChoice.Restart)
            CrashReporter.StartSelf();
    }

    // Anything thrown from an event handler or an async void method lands here.
    // Report it, then let the user decide whether the process is still trustworthy.
    async void OnUiThreadException(object? sender, DispatcherUnhandledExceptionEventArgs e) {
        var record = CrashReporter.Capture(e.Exception, "Dispatcher.UnhandledException", fatal: false);
        e.Handled = true;
        if (_crashWindowOpen || _exiting)
            return;
        _crashWindowOpen = true;
        try {
            var choice = await new CrashWindow().ShowAsync(record, recoverable: true, _mainWindow is { IsVisible: true } ? _mainWindow : null);
            if (choice == CrashChoice.Continue)
                return;
            _restartAfterExit = choice == CrashChoice.Restart;
            RequestExit();
        } finally {
            _crashWindowOpen = false;
        }
    }

    // EA builds report crashes unconditionally; this only makes sure nobody is surprised by it.
    async System.Threading.Tasks.Task ShowTelemetryNoticeAsync(Window main, AppSettings settings) {
        if (_noticeShowing || settings.TelemetryNoticeVersion >= Telemetry.NoticeVersion)
            return;
        _noticeShowing = true;
        try {
            await new FAContentDialog {
                Title = "关于崩溃报告与遥测",
                Content = new StackPanel {
                    Spacing = 10, MaxWidth = 460,
                    Children = {
                        new TextBlock {
                            Text = "当前是 EA（早期体验）版本。为了尽快发现并修复问题，崩溃报告与基础遥测在此版本中强制开启，暂时无法关闭。",
                            TextWrapping = Avalonia.Media.TextWrapping.Wrap
                        },
                        new TextBlock {
                            Text = "会上传：\n• 未处理异常的类型、信息与堆栈\n• Desuwa 版本、系统版本与每次启动的会话统计\n• 一个随机生成的匿名安装 ID",
                            TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 13
                        },
                        new TextBlock {
                            Text = "不会上传壁纸、素材或文件内容；错误信息中的用户目录和用户名会在上传前被替换。正式版会提供开关。",
                            TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 13, Opacity = 0.8
                        }
                    }
                },
                PrimaryButtonText = "我知道了",
                DefaultButton = FAContentDialogButton.Primary
            }.ShowAsync(main);
            settings.TelemetryNoticeVersion = Telemetry.NoticeVersion;
            settings.Save();
        } finally {
            _noticeShowing = false;
        }
    }

    void ShowMainWindowInternal(bool showGallery = false) {
        if (_displays is null || _mainWindow is null)
            return;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow is null)
            desktop.MainWindow = _mainWindow;
        if (showGallery && _mainWindow is MainWindow mainWindow)
            mainWindow.ShowGallery();
        if (showGallery)
            _displays.RevealMainWindow();
        else
            _displays.ShowMainWindow();
    }

    void ShowMainWindow(object? sender, EventArgs e) => ShowMainWindowInternal();

    void ExitApplication(object? sender, EventArgs e) => RequestExit();

    void RequestRestart() {
        _restartAfterExit = true;
        RequestExit();
    }

    async void RequestExit() {
        if (_exiting || _displays == null || _mainWindow == null ||
            ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        _exiting = true;
        while (!_displays.CloseEditor() || !_displays.FlushAll()) {
            ShowMainWindowInternal(showGallery: true);
            var failures = _displays.SaveFailures;
            var details = failures.Count > 0
                ? string.Join(Environment.NewLine, failures.Select(static f => f.Message).Distinct())
                : (!string.IsNullOrWhiteSpace(_displays.Notice) ? _displays.Notice : "部分场景或预置尚未保存。");
            var result = await new FAContentDialog {
                Title = "场景尚未保存",
                Content = details,
                PrimaryButtonText = "重试保存",
                SecondaryButtonText = "不保存并退出",
                CloseButtonText = "取消",
                DefaultButton = FAContentDialogButton.Primary
            }.ShowAsync(_mainWindow);
            if (result == FAContentDialogResult.Secondary) {
                _displays.DiscardEditor();
                break;
            }
            if (result != FAContentDialogResult.Primary) {
                _exiting = false;
                _restartAfterExit = false;
                return;
            }
        }
        desktop.Shutdown();
    }
}
