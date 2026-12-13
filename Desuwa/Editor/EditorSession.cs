using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desuwa.Coup;
using Desuwa.Coup.Avalonia;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Runtime;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.Editor;

internal sealed class EditorSession : IDisposable {
    // Attach only input canvases to the icon host, even when the scene is under the icons.
    // The desktop service remains responsible for the panic hotkey and shell recovery.
    readonly DesktopCoupCoordinator _overlays = new(new CoupOptions { PanicHotKey = null });
    readonly List<EditorOverlayWindow> _windows = [];
    readonly EditorToolbarWindow _toolbar = new();
    readonly EditorWorkspace _workspace;
    readonly EditorToolWindow _tools = new();
    InspectorSession? _inspector;
    readonly HierarchyCommands _commands;
    readonly ScenePersistence _storage;
    readonly SceneSession _session;
    readonly Action _finish;
    bool _disposed;

    internal EditorSession(SceneSession session, ScenePersistence storage, Action finish) {
        _finish = finish;
        _session = session;
        _storage = storage;
        _toolbar.DataContext = storage;
        _toolbar.SaveRequested += Save;
        _workspace = new EditorWorkspace(session.Registry);
        _commands = new HierarchyCommands(session, _workspace, _tools.OpenCatalog);
        _workspace.SelectionChanged += UpdateSelection;
    }

    internal string? Open(Window main, AvaloniaDesktopHost host, IReadOnlyList<(MonitorInfo Monitor, DesktopWindow Desktop)> targets) {
        if (targets.Count == 0)
            return "没有正在显示此壁纸的显示器。";

        foreach (var (monitor, desktop) in targets) {
            if (desktop.Content is not SceneSurface surface)
                return "目标显示器的画布不可用。";

            var window = new EditorOverlayWindow(monitor);
            _windows.Add(window);
            Prepare(window, main);
            window.AddHandler(InputElement.PointerPressedEvent, ActivateToolbar, RoutingStrategies.Tunnel);
            window.Show();
            if (window.ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
                return "当前系统不支持透明编辑层。";

            var hwnd = window.TryGetPlatformHandle()!.Handle;
            var result = _overlays.Attach(CoupMode.ProgmanTakeover, monitor, hwnd, host.LastTree);
            if (!result.Succeeded)
                return result.FailureReason ?? "无法挂载编辑层。";

            _workspace.Add(surface, window.Canvas);
        }

        _session.SetEditing(true);
        Prepare(_toolbar, main);
        _tools.Initialize(main, _commands);
        _tools.AddHandler(InputElement.KeyDownEvent, OnSaveKey, RoutingStrategies.Tunnel);
        _workspace.StructureChanged += _tools.SyncSelection;
        _toolbar.ToolsToggled += ToggleTools;
        _tools.HideRequested += HideTools;
        _toolbar.SetSelection(_workspace.SelectionCount);
        var screen = main.Screens.ScreenFromWindow(main) ?? main.Screens.Primary!;
        main.Hide();
        _toolbar.ShowOn(screen);
        ShowTools();
        return null;
    }

    void Prepare(Window window, Window main) {
        var theme = window.Bind(Window.RequestedThemeVariantProperty, main.GetObservable(Window.ActualThemeVariantProperty));
        window.Closed += (_, _) => theme.Dispose();
        window.Closed += OnClosed;
        window.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    internal bool ReassertZOrder(DesktopTreeSnapshot tree) {
        // A shell refresh can move the real Coup windows above our input canvases.
        foreach (var window in _windows) {
            if (window.TryGetPlatformHandle() is not { } handle ||
                !_overlays.ReassertZOrder(CoupMode.ProgmanTakeover, handle.Handle, tree))
                return false;
        }
        return true;
    }

    void ToggleTools() {
        if (_toolbar.ToolsVisible)
            ShowTools();
        else
            HideTools();
    }

    void ShowTools() {
        if (_tools.IsVisible)
            return;
        _toolbar.ToolsVisible = true;
        _tools.ShowOn(_toolbar.Screens.ScreenFromWindow(_toolbar) ?? _toolbar.Screens.Primary!);
        _inspector = new InspectorSession(_workspace, _commands.Registry, _tools);
    }

    void HideTools() {
        _toolbar.ToolsVisible = false;
        _tools.HidePanel();
        _inspector?.Dispose();
        _inspector = null;
        _toolbar.Activate();
    }

    void ActivateToolbar(object? sender, PointerPressedEventArgs e) {
        _tools.EndInput();
        if (!_toolbar.IsActive)
            _toolbar.Activate();
    }

    void UpdateSelection() {
        _toolbar.SetSelection(_workspace.SelectionCount);
        if (_tools.IsVisible)
            _tools.SyncSelection();
    }

    void Save() {
        _tools.EndInput();
        _storage.Save();
    }

    void OnSaveKey(object? sender, KeyEventArgs e) {
        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control) {
            e.Handled = true;
            Save();
        }
    }

    void OnKeyDown(object? sender, KeyEventArgs e) {
        OnSaveKey(sender, e);
        if (e.Handled)
            return;
        if (e.Key == Key.Escape) {
            e.Handled = true;
            if (!_workspace.CancelOrDeselect())
                _finish();
        } else if (!_workspace.IsDragging && e.KeyModifiers == KeyModifiers.None && e.Key is Key.F2 or Key.Delete or Key.Insert) {
            if (e.Key != Key.Delete)
                ShowTools();
            _tools.ExecuteShortcut(e.Key);
            e.Handled = true;
        } else if (_workspace.HandleKey(e)) {
            e.Handled = true;
        }
    }

    void OnClosed(object? sender, EventArgs e) => RequestFinish();

    // Alt+F4 and Explorer teardown can arrive inside WM_DESTROY.
    internal void RequestFinish() {
        Dispatcher.UIThread.Post(() => {
            if (!_disposed)
                _finish();
        });
    }

    void Close(Window window) {
        window.Closed -= OnClosed;
        window.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        if (window.TryGetPlatformHandle() is not null)
            window.Close();
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _session.SetEditing(false);
        _workspace.SelectionChanged -= UpdateSelection;
        _toolbar.SaveRequested -= Save;
        _tools.RemoveHandler(InputElement.KeyDownEvent, OnSaveKey);
        _workspace.StructureChanged -= _tools.SyncSelection;
        _toolbar.ToolsToggled -= ToggleTools;
        _tools.HideRequested -= HideTools;
        _tools.EndInput();
        _inspector?.Dispose();
        _tools.Shutdown();
        _workspace.Dispose();
        Close(_toolbar);
        foreach (var window in _windows) {
            window.RemoveHandler(InputElement.PointerPressedEvent, ActivateToolbar);
            Close(window);
        }
        _overlays.Dispose();
    }
}
