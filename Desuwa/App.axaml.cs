using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Desuwa.Coup;
using Desuwa.Coup.Avalonia;
using Desuwa.ViewModels;
using Desuwa.Views;
using DesktopPixelPoint = Desuwa.Coup.PixelPoint;

namespace Desuwa;

public partial class App : Application {
    AvaloniaDesktopHost? _desktopHost;

    public override void Initialize() {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Startup += (_, _) => StartDesktop(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop) {
        Dictionary<IntPtr, MainViewModel> models = new Dictionary<nint, MainViewModel>();
        DesktopPixelPoint? lastUnderlayPointer = null;
        string underlayScreenPosition = MainViewModel.NoUnderlayScreenPosition;
        long underlayWheelTotal = 0;
        bool enableTransparency = Program.HasTransparencyFlag(desktop.Args);
        Win32CompositionMode? preferredComposition = Program.ParseCompositionMode(desktop.Args);
        string compositionLabel = preferredComposition?.ToString()
            ?? (enableTransparency ? "WinUIComposition (auto)" : "LowLatencyDxgiSwapChain (auto)");
        AvaloniaDesktopHost host = new AvaloniaDesktopHost(CreateWindow);
        _desktopHost = host;

        host.StateChanged += (_, _) => {
            SyncUnderlayPointerState(host);
            SyncDesktopIconsState();
            IReadOnlyList<ChildWindowInfo> progmanChildren = host.InspectProgmanChildren();
            foreach (MonitorInfo monitor in host.Monitors) {
                if (models.TryGetValue(monitor.MonitorId, out MainViewModel? model)) {
                    model.UpdateDiagnostics(monitor, host.CurrentMode, host.LastTree, host.IsPanicHotKeyRegistered,
                        host.Status, host.AttachResults.TryGetValue(monitor.MonitorId, out AttachResult result) ? result : null,
                        progmanChildren, enableTransparency, compositionLabel);
                }
            }
        };
        host.UnderlayPointerObserved += (_, sample) => {
            if (!host.EnableUnderlayPointerObserver || host.CurrentMode != CoupMode.WallpaperUnderlay)
                return;

            if (lastUnderlayPointer != sample.ScreenPosition) {
                lastUnderlayPointer = sample.ScreenPosition;
                underlayScreenPosition = $"屏幕 (px)   X {sample.ScreenPosition.X}, Y {sample.ScreenPosition.Y}";
            }
            underlayWheelTotal += sample.WheelDelta;
            UpdateUnderlayPointerReadouts(host);
        };
        host.LastDetachedWindowClosed += (_, _) => desktop.Shutdown();
        desktop.Exit += (_, _) => {
            _desktopHost = null;
            host.Dispose();
        };
        host.Start();
        return;

        Window CreateWindow(MonitorInfo monitor, CoupMode mode) {
            if (!models.TryGetValue(monitor.MonitorId, out MainViewModel? model)) {
                model = new MainViewModel {
                    TakeoverRequested = () => _desktopHost?.SwitchMode(CoupMode.ProgmanTakeover),
                    UnderlayRequested = () => _desktopHost?.SwitchMode(CoupMode.WallpaperUnderlay),
                    DetachRequested = () => _desktopHost?.SwitchMode(CoupMode.Detached),
                    ProbeRequested = () => _desktopHost?.ProbeDesktopTree(),
                    ExitRequested = () => desktop.Shutdown(),
                    UnderlayPointerObserverChanged = SetUnderlayPointerObserver,
                    HideDesktopIconsChanged = SetDesktopIconsHidden,
                };
                models.Add(monitor.MonitorId, model);
            }
            model.IsUnderlayPointerObserverEnabled = _desktopHost?.EnableUnderlayPointerObserver == true;
            model.HideDesktopIcons = DesktopIcons.AreVisible() == false;
            bool observing = mode == CoupMode.WallpaperUnderlay && model.IsUnderlayPointerObserverEnabled;
            model.UpdateUnderlayPointer(monitor, observing ? lastUnderlayPointer : null,
                observing ? underlayScreenPosition : MainViewModel.NoUnderlayScreenPosition, underlayWheelTotal);

            return new MainWindow(enableTransparency) {
                DataContext = model,
                Title = $"Desuwa · {monitor.DeviceName}",
            };
        }

        void SetUnderlayPointerObserver(bool enabled) {
            if (_desktopHost is not { } desktopHost || desktopHost.EnableUnderlayPointerObserver == enabled)
                return;

            desktopHost.EnableUnderlayPointerObserver = enabled;
        }

        void SetDesktopIconsHidden(bool hidden) {
            bool currentlyHidden = DesktopIcons.AreVisible() == false;
            if (currentlyHidden == hidden)
                return;

            DesktopIcons.TrySetVisible(!hidden);
            SyncDesktopIconsState();
        }

        void SyncDesktopIconsState() {
            bool hidden = DesktopIcons.AreVisible() == false;
            foreach (MainViewModel model in models.Values)
                model.HideDesktopIcons = hidden;
        }

        void SyncUnderlayPointerState(AvaloniaDesktopHost desktopHost) {
            bool enabled = desktopHost.EnableUnderlayPointerObserver;
            if (!enabled || desktopHost.CurrentMode != CoupMode.WallpaperUnderlay) {
                lastUnderlayPointer = null;
                underlayScreenPosition = MainViewModel.NoUnderlayScreenPosition;
            }

            foreach (MainViewModel model in models.Values)
                model.IsUnderlayPointerObserverEnabled = enabled;

            UpdateUnderlayPointerReadouts(desktopHost);
        }

        void UpdateUnderlayPointerReadouts(AvaloniaDesktopHost desktopHost) {
            foreach (MonitorInfo monitor in desktopHost.Monitors) {
                if (models.TryGetValue(monitor.MonitorId, out MainViewModel? model)) {
                    model.UpdateUnderlayPointer(monitor, lastUnderlayPointer, underlayScreenPosition, underlayWheelTotal);
                }
            }
        }
    }
}