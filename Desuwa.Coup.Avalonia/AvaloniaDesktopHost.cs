using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using AvaloniaPixelPoint = Avalonia.PixelPoint;

namespace Desuwa.Coup.Avalonia;

public sealed class AvaloniaDesktopHost : IDisposable
{
    static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(200);
    readonly Func<MonitorInfo, CoupMode, Window?> _windowFactory;
    readonly CoupOptions? _options;
    readonly Dictionary<nint, Surface> _surfaces = [];
    readonly Dictionary<nint, AttachResult> _attachResults = [];
    readonly DispatcherTimer _refreshTimer;
    readonly Lock _pointerLock = new();
    DesktopCoupCoordinator? _coordinator;
    string _status = "Not started.";
    string? _pointerObserverError;
    UnderlayPointerSample? _pendingPointer;
    bool _acceptPointerSamples;
    bool _pointerDispatchQueued;
    bool _enableUnderlayPointerObserver;
    bool _pointerObserverRegistered;
    bool _rebuildPending;
    bool _disposed;

    public AvaloniaDesktopHost(Func<MonitorInfo, CoupMode, Window?> windowFactory, CoupOptions? options = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(windowFactory);
        _windowFactory = windowFactory;
        _options = options;
        AttachResults = new ReadOnlyDictionary<nint, AttachResult>(_attachResults);
        _refreshTimer = new DispatcherTimer(RefreshDelay, DispatcherPriority.Background, Dispatcher.UIThread);
        _refreshTimer.Tick += RefreshTopology;
    }

    public CoupMode CurrentMode { get; private set; }
    public bool IsRecovering => _rebuildPending;
    public bool ShowDetachedWindows { get; init; } = true;
    public DesktopTreeSnapshot LastTree { get; private set; }
    public IReadOnlyList<MonitorInfo> Monitors { get; private set; } = [];
    public bool IsPanicHotKeyRegistered { get => _coordinator?.IsPanicHotKeyRegistered == true; }

    public string Status => _pointerObserverError is null ? _status : $"{_status} {_pointerObserverError}";
    public IReadOnlyDictionary<nint, AttachResult> AttachResults { get; }

    public bool EnableUnderlayPointerObserver
    {
        get => _enableUnderlayPointerObserver;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_enableUnderlayPointerObserver == value)
                return;

            _enableUnderlayPointerObserver = value;
            UpdatePointerObserver();
            Notify(monitorsChanged: false);
        }
    }

    public event EventHandler? MonitorsUpdated;
    public event EventHandler? StateChanged;
    public event EventHandler? LastDetachedWindowClosed;
    public event EventHandler<UnderlayPointerSample>? UnderlayPointerObserved;

    public void Start() => Start(CoupMode.ProgmanTakeover);

    public void Start(CoupMode initialMode)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Enum.IsDefined(initialMode))
            throw new ArgumentOutOfRangeException(nameof(initialMode));
        if (_coordinator is null)
        {
            _coordinator = new DesktopCoupCoordinator(_options);
            _coordinator.TaskbarCreated += OnTaskbarCreated;
            _coordinator.DisplayChanged += OnTopologyChanged;
            _coordinator.SettingChanged += OnTopologyChanged;
            _coordinator.PanicHotKeyPressed += OnPanicHotKeyPressed;
            _coordinator.UnderlayPointerObserved += OnUnderlayPointerObserved;
        }

        ChangeMode(initialMode, panic: false);
    }

    public void SwitchMode(CoupMode mode)
    {
        VerifyStarted();
        if (mode is not (CoupMode.Detached or CoupMode.ProgmanTakeover or CoupMode.WallpaperUnderlay))
            throw new ArgumentOutOfRangeException(nameof(mode));

        ChangeMode(mode, panic: false);
    }

    public void SyncMonitors()
    {
        VerifyStarted();
        ChangeMode(CurrentMode, panic: false);
    }

    public void SyncMonitor(nint monitorId)
    {
        VerifyStarted();
        if (CurrentMode != CoupMode.Detached && _rebuildPending)
            return;

        bool monitorsChanged = false;
        MonitorInfo? monitor = FindMonitor(monitorId);
        if (monitor is null)
        {
            monitorsChanged = RefreshMonitors();
            monitor = FindMonitor(monitorId);
            if (monitorsChanged)
                QueueRefresh();
        }

        if (_surfaces.Remove(monitorId, out Surface? existing))
            CloseSurface(existing);
        _attachResults.Remove(monitorId);

        try
        {
            if (monitor is null)
                return;

            if (CurrentMode == CoupMode.Detached)
            {
                if (ShowDetachedWindows)
                    ShowSurface(monitor);
                return;
            }

            if (!Coordinator.IsValidWindow(LastTree.GetHostHwnd(CurrentMode)))
            {
                LastTree = Coordinator.ProbeDesktopTree(allowSpawnWorker: CurrentMode == CoupMode.WallpaperUnderlay);
                if (!Coordinator.IsValidWindow(LastTree.GetHostHwnd(CurrentMode)))
                {
                    QueueAttachedRecovery();
                    return;
                }
            }

            if (AttachSurface(monitor))
                _status = $"{CurrentMode} active.";
        }
        finally
        {
            UpdatePointerObserver();
            Notify(monitorsChanged);
        }
    }

    public DesktopTreeSnapshot ProbeDesktopTree()
    {
        VerifyStarted();
        LastTree = Coordinator.ProbeDesktopTree(allowSpawnWorker: true);
        _status = $"Desktop topology probed: {LastTree.TopologyKind}.";
        if (CurrentMode != CoupMode.Detached)
            QueueRefresh();

        Notify(monitorsChanged: false);
        return LastTree;
    }

    public IReadOnlyList<ChildWindowInfo> InspectProgmanChildren()
    {
        Dispatcher.UIThread.VerifyAccess();
        return _disposed || _coordinator is null ? [] : _coordinator.InspectHostChildren(LastTree.ProgmanHwnd);
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed)
            return;

        _disposed = true;
        CancelRefresh();
        _refreshTimer.Tick -= RefreshTopology;
        SetPointerObserverActive(false);
        try
        {
            CloseAllSurfaces();
        }
        finally
        {
            if (_coordinator is { } coordinator)
            {
                coordinator.TaskbarCreated -= OnTaskbarCreated;
                coordinator.DisplayChanged -= OnTopologyChanged;
                coordinator.SettingChanged -= OnTopologyChanged;
                coordinator.PanicHotKeyPressed -= OnPanicHotKeyPressed;
                coordinator.UnderlayPointerObserved -= OnUnderlayPointerObserved;
                _coordinator = null;
                coordinator.Dispose();
            }
        }
        CurrentMode = CoupMode.Detached;
        _attachResults.Clear();
        _status = "Stopped.";
        Notify(monitorsChanged: false);
    }

    DesktopCoupCoordinator Coordinator { get => _coordinator ?? throw new InvalidOperationException("Start the desktop host first."); }

    void VerifyStarted()
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ = Coordinator;
    }

    void ChangeMode(CoupMode mode, bool panic)
    {
        bool rebuildPending = _rebuildPending;
        CancelRefresh();
        bool monitorsChanged = RefreshMonitors();
        LastTree = Coordinator.ProbeDesktopTree(allowSpawnWorker: mode == CoupMode.WallpaperUnderlay);
        if (mode != CoupMode.Detached)
        {
            if (CurrentMode != mode || rebuildPending || AttachedNeedsRebuild())
                RebuildAttached(mode);
            else
                RefreshAttached();
        }
        else
        {
            if (CurrentMode != mode)
            {
                _attachResults.Clear();
                EnterDetached(panic ? "Detached by the Panic hotkey." : "Detached.");
            }
            else
            {
                // Panic restores dismissed, minimized, or moved-offscreen windows as well.
                if (panic)
                {
                    CloseAllSurfaces();
                    _status = "Detached by the Panic hotkey.";
                }
                EnsureDetachedSurfaces();
            }
        }

        UpdatePointerObserver();
        Notify(monitorsChanged);
    }

    void OnTaskbarCreated(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed)
            return;

        _rebuildPending = CurrentMode != CoupMode.Detached;
        QueueRefresh();
    });

    void OnTopologyChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(QueueRefresh);

    void OnPanicHotKeyPressed(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed)
            ChangeMode(CoupMode.Detached, panic: true);
    });

    void UpdatePointerObserver() => SetPointerObserverActive(_enableUnderlayPointerObserver &&
        CurrentMode == CoupMode.WallpaperUnderlay && !_rebuildPending && _surfaces.Count != 0);

    void SetPointerObserverActive(bool active)
    {
        if (!active)
            StopPointerDelivery();
        _pointerObserverError = null;
        if (!active && !_pointerObserverRegistered)
            return;

        try
        {
            Coordinator.SetUnderlayPointerObserverEnabled(active);
            _pointerObserverRegistered = active;
            lock (_pointerLock)
                _acceptPointerSamples = active;
        }
        catch (Win32Exception ex)
        {
            StopPointerDelivery();
            _pointerObserverError = $"Pointer observer: {ex.Message}";
        }
    }

    void StopPointerDelivery()
    {
        lock (_pointerLock)
        {
            _acceptPointerSamples = false;
            _pendingPointer = null;
        }
    }

    void OnUnderlayPointerObserved(object? sender, UnderlayPointerSample sample)
    {
        lock (_pointerLock)
        {
            if (!_acceptPointerSamples)
                return;

            _pendingPointer = sample with { WheelDelta = (_pendingPointer?.WheelDelta ?? 0) + sample.WheelDelta };
            if (_pointerDispatchQueued)
                return;
            _pointerDispatchQueued = true;
        }
        Dispatcher.UIThread.Post(FlushPointerObservation, DispatcherPriority.Background);
    }

    void FlushPointerObservation()
    {
        UnderlayPointerSample? sample;
        lock (_pointerLock)
        {
            sample = _pendingPointer;
            _pendingPointer = null;
            _pointerDispatchQueued = false;
        }
        if (sample is { } observed)
            UnderlayPointerObserved?.Invoke(this, observed);
    }

    void QueueRefresh()
    {
        // Starting an active timer is a no-op: a stream of broadcasts cannot postpone recovery.
        if (!_disposed)
            _refreshTimer.Start();
    }

    void CancelRefresh()
    {
        _refreshTimer.Stop();
        _rebuildPending = false;
    }

    void RefreshTopology(object? sender, EventArgs e)
    {
        if (!_disposed)
            ChangeMode(CurrentMode, panic: false);
    }

    bool RefreshMonitors()
    {
        IReadOnlyList<MonitorInfo> monitors = Coordinator.RefreshMonitors();
        if (Monitors.SequenceEqual(monitors))
            return false;

        foreach (MonitorInfo previous in Monitors)
        {
            if (monitors.Any(monitor => monitor.MonitorId == previous.MonitorId &&
                    string.Equals(monitor.PersistentId, previous.PersistentId, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (_surfaces.Remove(previous.MonitorId, out Surface? surface))
                CloseSurface(surface);
            _attachResults.Remove(previous.MonitorId);
        }

        Monitors = monitors;
        return true;
    }

    bool AttachedNeedsRebuild()
    {
        if (!Coordinator.IsValidWindow(LastTree.GetHostHwnd(CurrentMode)))
            return true;

        foreach (Surface surface in _surfaces.Values)
        {
            if (surface.IsClosed || !Coordinator.IsAttached(CurrentMode, surface.Hwnd, LastTree))
                return true;
        }

        return false;
    }

    void RebuildAttached(CoupMode mode)
    {
        SetPointerObserverActive(false);
        CloseAllSurfaces();
        _attachResults.Clear();
        nint host = LastTree.GetHostHwnd(mode);
        if (!Coordinator.IsValidWindow(host))
        {
            if (CurrentMode == mode)
            {
                QueueAttachedRecovery();
                return;
            }

            string reason = mode == CoupMode.WallpaperUnderlay
                ? "The wallpaper WorkerW or its desktop host is unavailable."
                : "The desktop icon host is unavailable.";
            foreach (MonitorInfo monitor in Monitors)
                _attachResults.Add(monitor.MonitorId, new(false, reason, host, null));
            EnterDetached($"Detached: {reason}");
            return;
        }

        CurrentMode = mode;
        AddAttachedSurfaces();
    }

    void RefreshAttached()
    {
        foreach (MonitorInfo monitor in Monitors)
        {
            if (!_surfaces.TryGetValue(monitor.MonitorId, out Surface? surface))
                continue;

            if (!Coordinator.UpdateBounds(CurrentMode, monitor, surface.Hwnd, LastTree) ||
                !Coordinator.ReassertZOrder(CurrentMode, surface.Hwnd, LastTree))
            {
                // The shell may have changed since the probe. Re-probe after it settles.
                QueueAttachedRecovery();
                return;
            }
        }

        AddAttachedSurfaces();
    }

    void QueueAttachedRecovery()
    {
        _status = $"Recovering {CurrentMode}.";
        _rebuildPending = true;
        QueueRefresh();
    }

    void AddAttachedSurfaces()
    {
        foreach (MonitorInfo monitor in Monitors)
        {
            if (_surfaces.ContainsKey(monitor.MonitorId))
                continue;

            if (!AttachSurface(monitor))
                return;
        }

        _status = $"{CurrentMode} active.";
    }

    bool AttachSurface(MonitorInfo monitor)
    {
        nint host = LastTree.GetHostHwnd(CurrentMode);
        Surface? surface = ShowSurface(monitor);
        if (surface is null)
        {
            _attachResults.Remove(monitor.MonitorId);
            return true;
        }

        AttachResult result = surface.IsClosed || !Coordinator.IsValidWindow(surface.Hwnd)
            ? new AttachResult(false, "The canvas window has no live HWND.", host, null)
            : Coordinator.Attach(CurrentMode, monitor, surface.Hwnd, LastTree);
        if (result.Succeeded && (surface.IsClosed || !Coordinator.IsAttached(CurrentMode, surface.Hwnd, LastTree)))
            result = new(false, "The desktop host or canvas changed during attachment.", host, null);
        _attachResults[monitor.MonitorId] = result;

        if (result.Succeeded)
            return true;

        if (LastTree != Coordinator.ProbeDesktopTree())
        {
            if (_surfaces.Remove(monitor.MonitorId, out Surface? failed))
                CloseSurface(failed);
            QueueAttachedRecovery();
            return false;
        }

        EnterDetached($"Detached: {monitor.DeviceName}: {result.FailureReason}");
        return false;
    }

    MonitorInfo? FindMonitor(nint monitorId)
    {
        foreach (MonitorInfo monitor in Monitors)
        {
            if (monitor.MonitorId == monitorId)
                return monitor;
        }
        return null;
    }

    void EnterDetached(string status)
    {
        SetPointerObserverActive(false);
        CloseAllSurfaces();
        CurrentMode = CoupMode.Detached;
        _status = status;
        EnsureDetachedSurfaces();
    }

    void EnsureDetachedSurfaces()
    {
        if (!ShowDetachedWindows)
            return;

        foreach (MonitorInfo monitor in Monitors)
        {
            if (_surfaces.TryGetValue(monitor.MonitorId, out Surface? surface))
            {
                if (!surface.IsClosed)
                    continue;
                CloseSurface(surface);
                _surfaces.Remove(monitor.MonitorId);
            }

            ShowSurface(monitor);
        }
    }

    Surface? ShowSurface(MonitorInfo monitor)
    {
        Window? window = _windowFactory(monitor, CurrentMode);
        if (window is null)
            return null;
        bool detached = CurrentMode == CoupMode.Detached;
        window.WindowDecorations = detached ? WindowDecorations.Full : WindowDecorations.None;
        window.CanResize = window.CanMinimize = window.CanMaximize = detached;
        window.ShowInTaskbar = window.ShowActivated = detached;
        window.ExtendClientAreaToDecorationsHint = false;
        window.WindowState = WindowState.Normal;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.SizeToContent = SizeToContent.Manual;
        if (detached)
        {
            if (string.IsNullOrWhiteSpace(window.Title))
                window.Title = "Desuwa";
            PlaceDetachedWindow(window, monitor);
        }
        else
        {
            PixelRect bounds = monitor.MonitorBounds;
            window.Position = new AvaloniaPixelPoint(bounds.Left, bounds.Top);
            window.Width = bounds.Width / monitor.DpiScale;
            window.Height = bounds.Height / monitor.DpiScale;
        }

        Surface surface = new Surface(window);
        _surfaces.Add(monitor.MonitorId, surface);
        window.Closed += OnWindowClosed;
        window.Show();
        surface.Hwnd = window.TryGetPlatformHandle()?.Handle ?? 0;
        return surface;
    }

    static void PlaceDetachedWindow(Window window, MonitorInfo monitor)
    {
        PixelRect work = monitor.WorkAreaBounds;
        double scale = monitor.DpiScale;
        // Move the hidden HWND to its target DPI before reading the title bar and border size.
        window.Position = new AvaloniaPixelPoint(work.Left, work.Top);
        Size frame = window.FrameSize is { } size ? size - window.ClientSize : default;
        double frameWidth = Math.Max(0, frame.Width);
        double frameHeight = Math.Max(0, frame.Height);
        window.Width = Math.Clamp(work.Width / scale - frameWidth, 1, 960);
        window.Height = Math.Clamp(work.Height / scale - frameHeight, 1, 640);
        int width = (int)Math.Ceiling((window.Width + frameWidth) * scale);
        int height = (int)Math.Ceiling((window.Height + frameHeight) * scale);
        window.Position = new AvaloniaPixelPoint(
            work.Left + Math.Max(0, work.Width - width) / 2,
            work.Top + Math.Max(0, work.Height - height) / 2);
    }

    void OnWindowClosed(object? sender, EventArgs e)
    {
        foreach ((IntPtr monitorId, Surface surface) in _surfaces)
        {
            if (!ReferenceEquals(sender, surface.Window))
                continue;

            surface.IsClosed = true;
            // Avalonia can raise Closed from WM_DESTROY. Let the native stack unwind first.
            Dispatcher.UIThread.Post(() => HandleClosedSurface(monitorId, surface));
            break;
        }
    }

    void HandleClosedSurface(nint monitorId, Surface surface)
    {
        if (_disposed || !_surfaces.TryGetValue(monitorId, out Surface? current) || current != surface)
            return;

        if (CurrentMode != CoupMode.Detached)
        {
            _surfaces.Remove(monitorId);
            _attachResults.Remove(monitorId);
            CloseSurface(surface);
            UpdatePointerObserver();
            QueueRefresh();
            return;
        }

        _surfaces.Remove(monitorId);
        CloseSurface(surface);
        if (_surfaces.Count == 0)
        {
            if (LastDetachedWindowClosed is { } closed)
            {
                closed(this, EventArgs.Empty);
                return;
            }

            QueueRefresh();
        }
        Notify(monitorsChanged: false);
    }

    void CloseAllSurfaces()
    {
        foreach (Surface surface in _surfaces.Values)
            CloseSurface(surface);
        _surfaces.Clear();
    }

    void CloseSurface(Surface surface)
    {
        Window window = surface.Window;
        window.Closed -= OnWindowClosed;
        try
        {
            if (!surface.IsClosed)
                window.Close();
        }
        finally
        {
            _coordinator?.ReleaseHost(surface.Hwnd);
        }
    }

    void Notify(bool monitorsChanged)
    {
        if (monitorsChanged)
            MonitorsUpdated?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    sealed class Surface(Window window)
    {
        public Window Window { get; } = window;
        public nint Hwnd { get; set; }
        public bool IsClosed { get; set; }
    }
}
