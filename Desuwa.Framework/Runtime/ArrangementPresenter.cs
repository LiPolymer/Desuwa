using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.Framework.Arrangements;

namespace Desuwa.Framework.Runtime;

public abstract class ArrangementPresenter<TArrangement, TPlacement>(TArrangement arrangement) : IArrangementPresenter
    where TArrangement : Arrangement<TPlacement>
    where TPlacement : Placement, new() {
    readonly Dictionary<ElementHost, (TPlacement Placement, PropertyChangedEventHandler Changed)> _bindings = [];

    public abstract Panel Panel { get; }

    public void Attach(ElementHost child) {
        var placement = arrangement.GetPlacement(child.Context.Element);
        PropertyChangedEventHandler changed = (sender, _) => {
            if (_bindings.TryGetValue(child, out var binding) && ReferenceEquals(sender, binding.Placement))
                ApplyPlacement(child, binding.Placement);
        };
        _bindings.Add(child, (placement, changed));
        placement.PropertyChanged += changed;
        try {
            ApplyPlacement(child, placement);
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
        ClearPlacement(child);
    }

    protected abstract void ApplyPlacement(ElementHost child, TPlacement placement);
    protected abstract void ClearPlacement(ElementHost child);

    public virtual void Dispose() {
        foreach (var (child, _) in _bindings)
            Detach(child);
    }
}
