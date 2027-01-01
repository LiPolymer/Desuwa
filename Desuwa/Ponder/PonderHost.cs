using System;
using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;

namespace Desuwa.Ponder;

/// <summary>
/// Manages the single non-modal <see cref="PonderWindow"/> centered on the owner editor's current monitor
/// without tethering its position to the editor window.
/// </summary>
internal sealed class PonderHost(Window owner) : IDisposable {
    PonderWindow? _window;
    readonly MotionTrack _attention = new(owner, amount => {
        if (owner is FloatingToolWindow { Body: { } body }) body.Opacity = 1 - amount * .24;
    });
    internal ViewModels.GalleryViewModel? Gallery { get; set; }

    public void Open(PonderDefinition definition, PluginRegistry registry, IServiceProvider services) {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(services);

        if (_window == null) {
            var window = new PonderWindow { Gallery = Gallery };
            var theme = window.Bind(Window.RequestedThemeVariantProperty, owner.GetObservable(Window.ActualThemeVariantProperty));
            window.Topmost = owner.Topmost;
            // Non-modal: return contrast as soon as the user goes back to editing.
            window.Activated += (_, _) => _attention.To(1, MotionDuration.Fast, MotionEase.WindowEnter);
            window.Deactivated += (_, _) => _attention.To(0, MotionDuration.Instant, MotionEase.Emphasized);
            window.Closed += (_, _) => {
                theme.Dispose();
                if (_window == window) {
                    _window = null;
                    _attention.To(0, MotionDuration.Instant, MotionEase.Emphasized);
                }
            };
            _window = window;
            window.Load(definition, registry, services);
            PlaceCenteredOnOwnerScreen(window);
            window.Show(owner);
        } else {
            _window.Load(definition, registry, services);
            _window.Activate();
        }
    }

    void PlaceCenteredOnOwnerScreen(PonderWindow window) {
        var screen = owner.Screens.ScreenFromWindow(owner);
        if (screen == null) {
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            return;
        }

        double scale = screen.Scaling > 0 ? screen.Scaling : 1;
        var area = screen.WorkingArea;
        double areaW = area.Width / scale;
        double areaH = area.Height / scale;

        double maxW = Math.Max(window.MinWidth, areaW - 48);
        double maxH = Math.Max(window.MinHeight, areaH - 48);
        window.Width = Math.Clamp(Math.Round(areaW * 0.78), window.MinWidth, Math.Min(1320, maxW));
        window.Height = Math.Clamp(Math.Round(areaH * 0.76), window.MinHeight, Math.Min(760, maxH));

        int pxW = (int)Math.Round(window.Width * scale);
        int pxH = (int)Math.Round(window.Height * scale);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(
            area.X + Math.Max(0, (area.Width - pxW) / 2),
            area.Y + Math.Max(0, (area.Height - pxH) / 2));
    }

    public void Dispose() {
        var window = _window;
        _window = null;
        window?.Close();
        _attention.Snap(0);
    }
}
