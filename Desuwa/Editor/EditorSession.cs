using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desuwa.Coup;
using Desuwa.Coup.Avalonia;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Runtime;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.Editor;

internal sealed class EditorOverrideController(Action<Guid> remove, Action commitPruning) {
    internal void Remove(Guid variableId) => remove(variableId);
    internal void CommitPruning() => commitPruning();
}

internal sealed record EditorPrefabContext(
    string Breadcrumb,
    Action SavePrefab,
    SceneSurface? InPlaceSurface = null,
    SceneSurface? InPlaceCoordinateRoot = null,
    Action<bool>? SetBackgroundDimmed = null);

internal sealed class EditorSession : IDisposable {
    // Attach only input canvases to the icon host, even when the scene is under the icons.
    // The desktop service remains responsible for the panic hotkey and shell recovery.
    DesktopCoupCoordinator? _overlays;
    readonly List<EditorOverlayWindow> _windows = [];
    readonly HashSet<Window> _observedWindows = [];
    readonly EditorWorkspace _workspace;
    readonly EditorToolWindow _tools = new();
    EditorCollaboration? _collaboration;
    readonly AssetLibrary? _library;
    readonly ScopedAssetServices? _scoped;
    readonly PrefabActions? _prefabs;
    readonly EditorOverrideController? _overrides;
    readonly EditorPrefabContext? _prefabContext;
    EditorAssetsWindow? _assets;
    VariablesWindow? _variables;
    BlockWindow? _blocks;
    ParametersWindow? _parameters;
    WallpaperMetadataWindow? _metadata;
    InspectorSession? _inspector;
    IDisposable? _windowOpened;
    IDisposable? _fieldActions;
    SceneObserver? _prefabObserver;
    bool _prefabObserverPending;
    readonly HierarchyCommands _commands;
    readonly ScenePersistence? _storage;
    readonly ModifierPrefabEditor? _modifierEditor;
    readonly SceneSession _session;
    readonly Action _finish;
    bool _disposed;

    internal EditorSession(SceneSession session, ScenePersistence? storage, Action finish,
        EditorOverrideController? overrides = null,
        string? sceneId = null,
        SceneLibrary? scenes = null,
        Action<Guid, Guid?>? openPrefabEditor = null,
        EditorPrefabContext? prefabContext = null, ModifierPrefabEditor? modifierEditor = null) {
        _modifierEditor = modifierEditor;
        _finish = finish;
        _overrides = overrides;
        _prefabContext = prefabContext;
        _session = session;
        _storage = storage;
        _tools.DataContext = storage;
        _library = session.Services.Get<AssetLibrary>();
        _scoped = session.Services.Get<ScopedAssetServices>();
        _tools.AssetsButton.IsVisible = _library != null;
        _tools.AssetsButton.IsCheckedChanged += ToggleAssets;
        _tools.VariablesButton.IsCheckedChanged += ToggleVariables;
        _tools.ParametersButton.IsCheckedChanged += ToggleParameters;
        _tools.SaveRequested += Save;
        _tools.FinishRequested += RequestFinish;
        _tools.ExitPickingRequested += () => _parameters?.StopPicking();
        _workspace = new EditorWorkspace(session.Registry, session.History) {
            ModifierHost = modifierEditor?.Host, EditingPrefab = prefabContext != null || modifierEditor != null
        };
        if (_workspace.EditingPrefab) {
            ToolTip.SetTip(_tools.VariablesButton, "预置变量");
            Avalonia.Automation.AutomationProperties.SetName(_tools.VariablesButton, "预置变量");
        }
        if (_scoped != null && !_workspace.EditingPrefab)
            _prefabs = new PrefabActions(session, _workspace, sceneId, scenes?.Bundles, openPrefabEditor);
        if (scenes != null && sceneId != null && !_workspace.EditingPrefab) {
            _tools.MetadataButton.IsVisible = true;
            _tools.MetadataButton.IsCheckedChanged += (_, _) => {
                if (!NeedsTool(_tools.MetadataButton.IsChecked, _metadata)) return;
                _metadata = new WallpaperMetadataWindow();
                _metadata.Closed += (_, _) => {
                    _metadata = null;
                    _tools.MetadataButton.IsChecked = false;
                };
                _metadata.ShowFor(_workspace, _tools, scenes, sceneId);
            };
        }
        _commands = new HierarchyCommands(session, _workspace, _tools.OpenCatalog, _prefabs, () => _tools);
        _workspace.SelectionChanged += UpdateSelection;
        _workspace.ParametersRequested += ShowParameters;
    }

    internal string? Open(Window main, AvaloniaDesktopHost host, IReadOnlyList<(MonitorInfo Monitor, DesktopWindow Desktop)> targets) {
        if (targets.Count == 0)
            return "没有正在显示此壁纸的显示器。";

        _session.SetEditing(true);
        foreach (var (monitor, desktop) in targets) {
            var surface = _prefabContext?.InPlaceSurface ?? desktop.Content as SceneSurface;
            if (surface == null)
                return "目标显示器的画布不可用。";

            var window = new EditorOverlayWindow(monitor);
            _windows.Add(window);
            Prepare(window, main);
            window.AddHandler(InputElement.PointerPressedEvent, ActivateTools, RoutingStrategies.Tunnel);
            window.Show();
            if (window.ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
                return "当前系统不支持透明编辑层。";

            var hwnd = window.TryGetPlatformHandle()!.Handle;
            _overlays ??= new DesktopCoupCoordinator(new CoupOptions { PanicHotKey = null });
            var result = _overlays.Attach(CoupMode.ProgmanTakeover, monitor, hwnd, host.LastTree);
            if (!result.Succeeded)
                return result.FailureReason ?? "无法挂载编辑层。";

            _workspace.Add(surface, window.Canvas, _prefabContext?.InPlaceCoordinateRoot);
            DragDrop.SetAllowDrop(window.Canvas, true);
            DragDrop.AddDragEnterHandler(window.Canvas, OnAssetDrag);
            DragDrop.AddDragOverHandler(window.Canvas, OnAssetDrag);
            DragDrop.AddDropHandler(window.Canvas, OnAssetDrag);
        }

        OpenTools(main, targets.Count);
        return null;
    }

    static bool NeedsTool(bool? requested, FloatingToolWindow? current) {
        if (current == null) return requested == true;
        if (requested == true) current.CancelDismiss();
        else current.DismissAnimated();
        return false;
    }

    void ToggleAssets(object? sender, RoutedEventArgs e) {
        if (!NeedsTool(_tools.AssetsButton.IsChecked, _assets)) return;
        _assets = new EditorAssetsWindow { Workspace = _workspace };
        _assets.Closed += (_, _) => {
            _assets = null;
            _tools.AssetsButton.IsChecked = false;
        };
        _assets.ShowFor(_library!, _tools, _scoped, _prefabs?.CanEditPrefabs == true ? id => _prefabs.EditPrefabById(id) : null);
    }

    void ToggleVariables(object? sender, RoutedEventArgs e) {
        if (!NeedsTool(_tools.VariablesButton.IsChecked, _variables)) return;
        _variables = new VariablesWindow();
        _variables.Closed += (_, _) => {
            _variables = null;
            _tools.VariablesButton.IsChecked = false;
        };
        _variables.ShowFor(_workspace, _tools, _overrides);
    }

    void ToggleBlocks(object? sender, RoutedEventArgs e) {
        if (!NeedsTool(_tools.BlocksButton.IsChecked, _blocks)) return;
        _blocks = new BlockWindow(_session, _workspace, _inspector!);
        _blocks.Closed += (_, _) => {
            _blocks = null;
            _tools.BlocksButton.IsChecked = false;
        };
        _blocks.ShowBeside(_tools);
    }

    void ShowBlocks(IDrivable model, string field) {
        _tools.BlocksButton.IsChecked = true;
        _blocks?.Activate();
        _blocks?.Locate(model, field);
    }

    void ToggleParameters(object? sender, RoutedEventArgs e) {
        if (!NeedsTool(_tools.ParametersButton.IsChecked, _parameters)) return;
        _parameters = new ParametersWindow();
        _parameters.PickingStateChanged += _tools.SetPicking;
        _parameters.Closed += (_, _) => {
            if (_parameters != null) _parameters.PickingStateChanged -= _tools.SetPicking;
            _tools.SetPicking(false);
            _parameters = null;
            _tools.ParametersButton.IsChecked = false;
        };
        _parameters.ShowFor(_workspace, _tools, LocateParameter);
    }

    void ShowParameters(IDrivable model, string? field) {
        _tools.ParametersButton.IsChecked = true;
        _parameters?.ShowSource(model, field);
    }

    void LocateParameter(ParameterSource source) {
        if (source.Variable is { } variable) {
            _tools.VariablesButton.IsChecked = true;
            _variables?.Locate(variable, source);
        } else if (_workspace.EditingModifierPrefab) {
            _tools.Activate();
            _inspector?.Locate(source);
        } else if (source.Element is { } element) {
            _tools.Search.Clear();
            _workspace.Select(element, false);
            _tools.Activate();
            _inspector?.Locate(source);
        }
    }

    void OnAssetDrag(object? sender, DragEventArgs e) {
        e.Handled = true;
        var copy = e.DragEffects & DragDropEffects.Copy;
        e.DragEffects = DragDropEffects.None;
        if (_disposed || copy == DragDropEffects.None || _workspace.IsDragging || _tools.CancelButton.IsVisible ||
            sender is not Canvas canvas)
            return;

        if (PrefabDrag.Read(e.DataTransfer) is { } prefab) {
            if (_scoped?.Describe(prefab.PrefabId)?.Kind != PrefabKind.Element)
                return;
            if (e.RoutedEvent != DragDrop.DropEvent) {
                e.DragEffects = copy;
                return;
            }
            _tools.EndInput();
            if (_commands.DropPrefab(canvas, e.GetPosition(canvas), prefab.PrefabId, prefab.Name)) {
                _tools.Notice.IsVisible = false;
                _tools.Search.Clear();
                _tools.SyncSelection();
                e.DragEffects = copy;
            }
            return;
        }

        if (AssetDrag.Read(e.DataTransfer) is not { } asset ||
            _library?.Find(asset.AssetId) is not { } entry || entry.Reference != asset ||
            _library.Kind(entry) is not { CreateElement: { } create } kind ||
            _library.Resolve(asset) is not { } path || !kind.Type.Accepts(path))
            return;
        if (e.RoutedEvent != DragDrop.DropEvent) {
            e.DragEffects = copy;
            return;
        }
        try {
            if (!kind.Type.Exists(path))
                throw new IOException("素材缺失或不可用。");
            _tools.EndInput();
            if (!_commands.DropElement(canvas, e.GetPosition(canvas), create(asset), entry.Name))
                throw new InvalidOperationException("无法确定画布位置。");
            _tools.Notice.IsVisible = false;
            _tools.Search.Clear();
            _tools.SyncSelection();
            e.DragEffects = copy;
        } catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or
                                     UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            _tools.Notice.Text = $"无法添加{entry.Name}：{ex.Message}";
            _tools.Notice.IsVisible = true;
        }
    }

    internal async Task<bool> OpenModifier(Window owner, EditorWorkspace? parent, Modifier[] originals) {
        var draft = _modifierEditor!.Host;
        var overlays = new List<(Panel Panel, Canvas Previous, Canvas Current)>();
        try {
            if (parent != null) {
                parent.CancelGesture();
                foreach (var layer in parent.Layers) {
                    var previous = layer.Overlay;
                    var overlay = new Canvas { Background = previous.Background };
                    if (previous.Parent is Panel panel) {
                        Grid.SetColumn(overlay, Grid.GetColumn(previous));
                        Grid.SetRow(overlay, Grid.GetRow(previous));
                        panel.Children.Add(overlay);
                        previous.IsVisible = false;
                        overlays.Add((panel, previous, overlay));
                    }
                    if (originals.Length > 0 && originals[0].Owner is { } host && layer.Surface.FindHost(host.Id) is { } target)
                        _workspace.Add(_session.CreateModifierPreview(target, originals, draft), overlay, layer.CoordinateRoot);
                }
            }
            if (_workspace.Layers.Count == 0)
                _workspace.Add(_session.CreateSurface(), new Canvas());
            _workspace.Select(draft, false);
            BindTools(owner, _workspace.Layers.Count, _modifierEditor.Title);
            _modifierEditor.Configure(_tools);
            _inspector = new InspectorSession(_workspace, _commands.Registry, _tools, _scoped);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _tools.Closed += (_, _) => closed.TrySetResult();
            if (parent != null) parent.ModifierTool = _tools;
            _tools.ShowBeside(owner);
            await closed.Task;
            return _tools.PrefabSaved;
        } finally {
            if (parent != null) parent.ModifierTool = null;
            foreach (var (panel, previous, current) in overlays) {
                panel.Children.Remove(current);
                previous.IsVisible = true;
            }
        }
    }

    void OpenTools(Window main, int displayCount) {
        BindTools(main, displayCount, _prefabContext?.Breadcrumb);
        var screen = main.Screens.ScreenFromWindow(main) ?? main.Screens.Primary!;
        main.Hide();
        _tools.ShowOn(screen);
        _inspector = new InspectorSession(_workspace, _commands.Registry, _tools, _scoped, _prefabs);
        _workspace.BlocksRequested += ShowBlocks;
        _tools.BlocksButton.IsCheckedChanged += ToggleBlocks;
        _tools.BlocksButton.IsVisible = true;
    }

    void BindTools(Window main, int displayCount, string? breadcrumb) {
        _tools.Initialize(main, _commands, displayCount, breadcrumb, _prefabContext?.SetBackgroundDimmed);
        if (!_workspace.EditingPrefab)
            _collaboration = new EditorCollaboration(_session, _workspace, _tools);
        _session.History.Changed += UpdateHistory;
        _tools.UndoButton.Click += Undo;
        _tools.RedoButton.Click += Redo;
        ObserveInput(_tools);
        _fieldActions = ParameterPicker.ContextActions(_workspace, _tools, source => {
            _tools.ParametersButton.IsChecked = true;
            _parameters?.Activate();
            _parameters?.Publish(source);
        });
        // Brush pickers are separate top levels. Their edits and gestures must
        // not collapse into a single step when the owner finally regains focus.
        _windowOpened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => {
            // The routed event precedes assignment of Owner in Show(owner).
            Dispatcher.UIThread.Post(() => {
                if (!_disposed && BelongsTo(window, _tools) && window != _assets && _observedWindows.Add(window)) {
                    ObserveInput(window);
                    window.KeyDown += OnPickerKeyDown;
                    window.Closed += (_, _) => _observedWindows.Remove(window);
                }
            }, DispatcherPriority.Loaded);
        });
        if (_workspace.EditingPrefab) {
            _tools.SetSaveStatusOverride("已保存");
            _prefabObserver = new SceneObserver(_session.Document, OnPrefabDocumentChanged);
            _prefabObserver.Arm();
        }
        _workspace.Checkpoint();
        UpdateHistory();
        _tools.AddHandler(InputElement.KeyDownEvent, OnToolsPreviewKeyDown, RoutingStrategies.Tunnel);
        _tools.KeyDown += OnToolsKeyDown;
        if (_modifierEditor == null) _workspace.StructureChanged += _tools.SyncSelection;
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
            if (_overlays == null || window.TryGetPlatformHandle() is not { } handle ||
                !_overlays.ReassertZOrder(CoupMode.ProgmanTakeover, handle.Handle, tree))
                return false;
        }
        return true;
    }

    void ActivateTools(object? sender, PointerPressedEventArgs e) {
        var active = _workspace.ModifierTool ?? _tools;
        active.EndInput();
        if (!active.IsActive)
            active.Activate();
    }

    void UpdateSelection() {
        if (_tools.IsVisible)
            _tools.SyncSelection();
    }

    void ObserveInput(Window window) {
        window.AddHandler(InputElement.PointerPressedEvent, OnEditBoundary, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerReleasedEvent, OnEditBoundary, RoutingStrategies.Bubble, true);
        window.AddHandler(DragDrop.DropEvent, OnEditBoundary, RoutingStrategies.Bubble, true);
        window.AddHandler(InputElement.LostFocusEvent, OnInputLostFocus, RoutingStrategies.Bubble, true);
        window.AddHandler(InputElement.KeyUpEvent, OnToolsKeyUp, RoutingStrategies.Bubble, true);
    }

    void OnEditBoundary(object? sender, RoutedEventArgs e) {
        if (_collaboration != null && e is PointerPressedEventArgs press)
            _collaboration.PressedPointer = press.Pointer;
        _workspace.Checkpoint();
    }

    void OnInputLostFocus(object? sender, RoutedEventArgs e) {
        if (e.Source is TextBox)
            _workspace.Checkpoint();
    }

    void OnToolsKeyUp(object? sender, KeyEventArgs e) {
        // Do not split a scrub when Shift changes its precision mid-drag.
        if (e.Key is Key.Enter or Key.Escape || e.Source is not TextBox &&
            e.Key is Key.Space or Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            _workspace.Checkpoint();
    }

    void UpdateHistory() {
        _tools.UndoButton.IsEnabled = _session.History.CanUndo;
        _tools.RedoButton.IsEnabled = _session.History.CanRedo;
    }

    void Undo(object? sender, RoutedEventArgs e) => Replay(false);
    void Redo(object? sender, RoutedEventArgs e) => Replay(true);

    void Replay(bool redo) {
        if (_workspace.IsDragging)
            return;
        _tools.EndInput();
        _tools.TryCancelCreation();
        _workspace.Replay(redo);
    }

    static bool BelongsTo(Window window, Window owner) {
        for (var current = window; current != null; current = current.Owner as Window) {
            if (current == owner)
                return true;
            if (current is EditorToolWindow) return false;
        }
        return false;
    }

    void OnPrefabDocumentChanged() {
        if (_disposed || _prefabObserverPending || _prefabObserver == null)
            return;
        _prefabObserverPending = true;
        Dispatcher.UIThread.Post(() => {
            _prefabObserverPending = false;
            if (_disposed || _prefabObserver == null)
                return;
            _tools.SetSaveStatusOverride("待保存");
            _modifierEditor?.Refresh();
            _prefabObserver.Arm();
        }, DispatcherPriority.Background);
    }

    void Save() {
        _tools.EndInput();
        _workspace.Checkpoint();
        if (_modifierEditor != null) {
            _ = _modifierEditor.SaveAsync(false);
        } else if (_prefabContext != null) {
            try {
                _prefabContext.SavePrefab();
                _tools.SetSaveStatusOverride("已保存");
                _tools.Notice.IsVisible = false;
                _prefabObserver?.Arm();
            } catch (Exception ex) {
                _tools.SetSaveStatusOverride("保存失败");
                _tools.Notice.Text = $"保存预置失败：{ex.Message}";
                _tools.Notice.IsVisible = true;
            }
        } else {
            _storage!.Save();
        }
        _overrides?.CommitPruning();
    }

    void OnCommonKey(KeyEventArgs e) {
        if (e.KeyModifiers != KeyModifiers.Control)
            return;
        if (e.Key == Key.S) {
            e.Handled = true;
            Save();
        } else if (e.Key == Key.F && !_workspace.IsDragging && _modifierEditor == null) {
            e.Handled = true;
            _tools.FocusSearch();
        }
    }

    void OnToolsPreviewKeyDown(object? sender, KeyEventArgs e) {
        OnCommonKey(e);
        if (e.Handled)
            return;
        if (_workspace.IsDragging && e.Key == Key.Escape) {
            _workspace.CancelGesture();
            e.Handled = true;
        } else if (_modifierEditor == null && e.Key is Key.Left or Key.Right or Key.Up or Key.Down &&
                   _tools.FocusManager?.GetFocusedElement() == null) {
            // After a canvas click focus is deliberately empty. Otherwise directional
            // focus navigation consumes the first nudge and jumps to a toolbar button.
            e.Handled = _workspace.HandleKey(e);
        }
    }

    void OnToolsKeyDown(object? sender, KeyEventArgs e) {
        // Bubble after the focused inspector, picker or reorder gesture. An
        // arrow key on a slider should not also nudge the selected element.
        if (!e.Handled && _tools.FocusManager?.GetFocusedElement() is not TextBox) {
            if (_inspector?.HandleModifierKey(e) == true) e.Handled = true;
            else OnKeyDown(sender, e);
        }
    }

    void OnPickerKeyDown(object? sender, KeyEventArgs e) {
        if (!e.Handled && sender is Window window && window.FocusManager?.GetFocusedElement() is not TextBox)
            OnHistoryKey(e);
    }

    void OnHistoryKey(KeyEventArgs e) {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.Z or Key.Y ||
            e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Z) {
            Replay(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
    }

    void OnKeyDown(object? sender, KeyEventArgs e) {
        OnCommonKey(e);
        OnHistoryKey(e);
        if (e.Handled || _modifierEditor != null)
            return;
        if (e.Key == Key.Escape) {
            e.Handled = true;
            if (!_tools.TryCancelCreation())
                _workspace.CancelOrDeselect();
        } else if (!_workspace.IsDragging &&
                   (e.KeyModifiers == KeyModifiers.None && e.Key is Key.F2 or Key.Delete or Key.Insert ||
                    e.KeyModifiers == KeyModifiers.Control && e.Key == Key.D)) {
            if (sender == _tools && _tools.IsInspectorFocused)
                return;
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
        _collaboration?.Dispose();
        _workspace.SelectionChanged -= UpdateSelection;
        _workspace.ParametersRequested -= ShowParameters;
        _workspace.BlocksRequested -= ShowBlocks;
        _tools.BlocksButton.IsCheckedChanged -= ToggleBlocks;
        _blocks?.Close();
        _tools.ParametersButton.IsCheckedChanged -= ToggleParameters;
        _metadata?.Close();
        _parameters?.Close();
        _session.History.Changed -= UpdateHistory;
        _tools.UndoButton.Click -= Undo;
        _tools.RedoButton.Click -= Redo;
        _windowOpened?.Dispose();
        _prefabObserver?.Dispose();
        _prefabObserver = null;
        _fieldActions?.Dispose();
        _tools.AssetsButton.IsCheckedChanged -= ToggleAssets;
        _assets?.Close();
        _tools.VariablesButton.IsCheckedChanged -= ToggleVariables;
        _variables?.Close();
        _tools.SaveRequested -= Save;
        _tools.FinishRequested -= RequestFinish;
        _tools.RemoveHandler(InputElement.KeyDownEvent, OnToolsPreviewKeyDown);
        _tools.KeyDown -= OnToolsKeyDown;
        _workspace.StructureChanged -= _tools.SyncSelection;
        _tools.EndInput();
        _inspector?.Dispose();
        _tools.Shutdown();
        _workspace.Checkpoint();
        _overrides?.CommitPruning();
        _workspace.ClearVariableOverrideBypasses(_session.VariableOverrides.Snapshot().Keys);
        if (_modifierEditor == null) _session.SetEditing(false);
        _workspace.Dispose();
        foreach (var window in _windows) {
            window.RemoveHandler(InputElement.PointerPressedEvent, ActivateTools);
            Close(window);
        }
        _overlays?.Dispose();
    }
}
