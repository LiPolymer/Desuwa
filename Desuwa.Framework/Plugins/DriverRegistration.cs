using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

public sealed class DriverRegistration : ModelRegistration<Driver> {
    internal DriverRegistration(string id, Type type, Func<Driver> factory) : base(id, type, factory) =>
        DriverDescriptor = new(this);

    public DriverSourceDescriptor DriverDescriptor { get; }

    public override Driver Create() {
        var driver = base.Create();
        driver.Bind(DriverDescriptor);
        return driver;
    }

    internal override void Prepare() {
        var d = DriverDescriptor;
        if (Id.StartsWith("core:", StringComparison.Ordinal) || d.Factory == null || string.IsNullOrWhiteSpace(d.Label))
            throw new InvalidOperationException($"Invalid driver registration '{Id}'.");
        d.Parameters = [.. GetFields()];
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (var field in d.Parameters)
            keys.Add(field.Id);
        foreach (var slot in GetDriverSlots()) {
            if (keys.Contains(slot.Id)) continue;
            ModelField.ValidateKey(slot.Id);
            if (slot.ReadBase == null)
                throw new InvalidOperationException($"Driver slot '{Id}.{slot.Id}' needs a base getter.");
            keys.Add(slot.Id);
            d.Parameters = d.Parameters.Add(new(slot.Id, slot.Label, DriverValue.DefaultFor(slot.Kind),
                slot.Min, slot.Max, slot.SmallChange, DisplayScale: slot.DisplayScale, Drivable: true) {
                ShowInInspector = false, Getter = slot.ReadBase, Active = slot.Active, Transient = true
            });
        }
        foreach (var stack in d.Stacks)
            if (!keys.Add(stack.Id)) throw new InvalidOperationException($"Duplicate stack '{stack.Id}' on '{Id}'.");
        if (d.TransparentStack is { } transparent && !d.Stacks.Any(s => s.Id == transparent))
            throw new InvalidOperationException($"Unknown transparent stack '{transparent}' on '{Id}'.");
    }
}
