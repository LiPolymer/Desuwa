using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Runtime;

public abstract class ArrangementPresenter<TArrangement, TPlacement>(TArrangement arrangement, ElementContext? context = null)
    : IArrangementPresenter
    where TArrangement : Arrangement<TPlacement>
    where TPlacement : Placement, new() {
    readonly Dictionary<ElementHost, BindingEntry> _bindings = [];

    public abstract Panel Panel { get; }
    protected ElementContext? OwnerContext { get; } = context;

    public void Attach(ElementHost child) {
        var placement = arrangement.GetPlacement(child.Context.Element);
        IDriverValues? drivers = null;
        IDisposable? driverHandle = null;
        PropertyChangedEventHandler changed = (sender, _) => {
            if (_bindings.TryGetValue(child, out var binding) && ReferenceEquals(sender, binding.Placement))
                ApplyPlacement(child, binding.Placement, binding.Drivers);
        };
        if (OwnerContext != null) {
            var slots = OwnerContext.Surface.Session.Registry[arrangement.GetType()].GetDriverSlotMap(placement: true);
            drivers = OwnerContext.Surface.Drivers.Bind(
                placement, slots, child.Context, child,
                () => {
                    if (_bindings.TryGetValue(child, out var binding))
                        ApplyPlacement(child, binding.Placement, binding.Drivers);
                },
                out driverHandle,
                isHostOwnedBorder: true);
        }
        _bindings.Add(child, new BindingEntry(placement, changed, drivers, driverHandle));
        placement.PropertyChanged += changed;
        try {
            ApplyPlacement(child, placement, drivers);
        } catch {
            Detach(child);
            throw;
        }
    }

    public void Detach(ElementHost child) {
        // The model has already removed the child or switched arrangements by this point.
        if (!_bindings.Remove(child, out var binding))
            return;
        binding.Placement.PropertyChanged -= binding.Changed;
        binding.DriverHandle?.Dispose();
        ClearPlacement(child);
    }

    protected IDriverValues? GetPlacementDrivers(ElementHost child) =>
        _bindings.TryGetValue(child, out var entry) ? entry.Drivers : null;

    protected virtual void ApplyPlacement(ElementHost child, TPlacement placement, IDriverValues? drivers) =>
        ApplyPlacement(child, placement);

    protected virtual void ApplyPlacement(ElementHost child, TPlacement placement) { }
    protected abstract void ClearPlacement(ElementHost child);

    public virtual void Dispose() {
        foreach (var child in _bindings.Keys.ToArray())
            Detach(child);
    }

    sealed record BindingEntry(TPlacement Placement, PropertyChangedEventHandler Changed, IDriverValues? Drivers, IDisposable? DriverHandle);
}
