using System.Collections.Immutable;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

/// <summary>
/// Registration and metadata for a driver operation.
/// <see cref="Input"/> and <see cref="OutputKind"/> describe a newly inserted operation;
/// <see cref="Resolve"/> is evaluated on configuration changes.
/// </summary>
public sealed class DriverRegistration : ModelRegistration<Driver> {
    internal DriverRegistration(string id, Type type, Func<Driver> factory) : base(id, type, factory) { }

    public string Label { get; internal set; } = "";
    public Func<Control>? IconFactory { get; internal set; }
    public string? Category { get; internal set; }
    public DriverSourceScope Scope { get; internal set; }
    public DriverValueKind OutputKind { get; internal set; }
    public DriverInput Input { get; internal set; }
    public PresentationActivity Activity { get; internal set; }
    public bool LiveOnly { get; internal set; }
    public ImmutableArray<ModelField> Parameters { get; internal set; } = [];
    public ImmutableArray<DriverStackSlot> Stacks { get; internal set; } = [];
    public string? TransparentStack { get; internal set; }
    public Func<Driver, bool>? Bypass { get; internal set; }
    public Func<Driver, DriverSignature>? Resolve { get; internal set; }
    public Func<Driver, string>? Summary { get; internal set; }
    public DriverPreview? Preview { get; internal set; }
    internal Action<Driver, DriverSlot>? Initializer { get; set; }
    internal Func<Driver, DriverContext, IDriverRuntime>? Factory { get; set; }

    public DriverSignature Signature(Driver operation) => Resolve?.Invoke(operation) ?? new(Input, OutputKind);

    /// <summary>Creates and binds a driver instance using this registration.</summary>
    public override Driver Create() {
        var driver = base.Create();
        driver.Bind(this);
        return driver;
    }

    /// <summary>Creates and binds a driver instance initialized for the target slot.</summary>
    public Driver Create(DriverSlot? slot) {
        var driver = Create();
        if (slot != null) Initializer?.Invoke(driver, slot);
        return driver;
    }

    public IDriverRuntime CreateRuntime(Driver driver, DriverContext context) => Factory!(driver, context);

    internal override void Prepare() {
        if (Id.StartsWith("core:", StringComparison.Ordinal) || Factory == null || string.IsNullOrWhiteSpace(Label))
            throw new InvalidOperationException($"Invalid driver registration '{Id}'.");
        Parameters = [.. GetFields()];
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (var field in Parameters)
            keys.Add(field.Id);
        foreach (var slot in GetDriverSlots()) {
            if (keys.Contains(slot.Id)) continue;
            ModelField.ValidateKey(slot.Id);
            if (slot.ReadBase == null)
                throw new InvalidOperationException($"Driver slot '{Id}.{slot.Id}' needs a base getter.");
            keys.Add(slot.Id);
            Parameters = Parameters.Add(new(slot.Id, slot.Label, DriverValue.DefaultFor(slot.Kind),
                slot.Min, slot.Max, slot.SmallChange, DisplayScale: slot.DisplayScale, Drivable: true) {
                ShowInInspector = false, Getter = slot.ReadBase, Active = slot.Active, Transient = true
            });
        }
        foreach (var stack in Stacks)
            if (!keys.Add(stack.Id)) throw new InvalidOperationException($"Duplicate stack '{stack.Id}' on '{Id}'.");
        if (TransparentStack is { } transparent && !Stacks.Any(s => s.Id == transparent))
            throw new InvalidOperationException($"Unknown transparent stack '{transparent}' on '{Id}'.");
    }
}
