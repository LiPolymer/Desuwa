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
        _tools.DataContext = storage;
        _tools.SaveRequested += Save;
        _tools.FinishRequested += RequestFinish;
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
            window.AddHandler(InputElement.PointerPressedEvent, ActivateTools, RoutingStrategies.Tunnel);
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
        _tools.Initialize(main, _commands, targets.Count);
        _tools.ShowDay(_session.Day);
        _tools.ShowExpressions(_session.Expressions);
        _tools.AddHandler(InputElement.KeyDownEvent, OnToolsPreviewKeyDown, RoutingStrategies.Tunnel);
        _tools.KeyDown += OnToolsKeyDown;
        _workspace.StructureChanged += _tools.SyncSelection;
        var screen = main.Screens.ScreenFromWindow(main) ?? main.Screens.Primary!;
        main.Hide();
        _tools.ShowOn(screen);
        _inspector = new InspectorSession(_workspace, _commands.Registry, _tools);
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

    void ActivateTools(object? sender, PointerPressedEventArgs e) {
        _tools.EndInput();
        if (!_tools.IsActive)
            _tools.Activate();
    }

    void UpdateSelection() {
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

    void OnToolsPreviewKeyDown(object? sender, KeyEventArgs e) {
        OnSaveKey(sender, e);
        if (!e.Handled && _workspace.IsDragging && e.Key == Key.Escape) {
            _workspace.CancelGesture();
            e.Handled = true;
        }
    }

    void OnToolsKeyDown(object? sender, KeyEventArgs e) {
        // Bubble after the focused inspector, picker or reorder gesture. An
        // arrow key on a slider should not also nudge the selected element.
        if (!e.Handled && _tools.FocusManager?.GetFocusedElement() is not TextBox)
            OnKeyDown(sender, e);
    }

    void OnKeyDown(object? sender, KeyEventArgs e) {
        OnSaveKey(sender, e);
        if (e.Handled)
            return;
        if (e.Key == Key.Escape) {
            e.Handled = true;
            if (!_tools.TryCancelCreation() && !_workspace.CancelOrDeselect())
                _finish();
        } else if (!_workspace.IsDragging && e.KeyModifiers == KeyModifiers.None && e.Key is Key.F2 or Key.Delete or Key.Insert) {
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
        _workspace.SelectionChanged -= UpdateSelection;
        _tools.SaveRequested -= Save;
        _tools.FinishRequested -= RequestFinish;
        _tools.RemoveHandler(InputElement.KeyDownEvent, OnToolsPreviewKeyDown);
        _tools.KeyDown -= OnToolsKeyDown;
        _workspace.StructureChanged -= _tools.SyncSelection;
        _tools.EndInput();
        _inspector?.Dispose();
        _tools.Shutdown();
        _workspace.Dispose();
        _session.SetEditing(false);
        foreach (var window in _windows) {
            window.RemoveHandler(InputElement.PointerPressedEvent, ActivateTools);
            Close(window);
        }
        _overlays.Dispose();
    }
}
