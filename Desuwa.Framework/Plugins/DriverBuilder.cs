using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public sealed class DriverBuilder<T> : InspectorBuilder<T, DriverBuilder<T>> where T : Driver {
    internal DriverBuilder(PluginRegistration entry) : base(entry) => entry.DriverDescriptor = new(entry);
    DriverSourceDescriptor Descriptor => !Entry.Published ? Entry.DriverDescriptor! :
        throw new InvalidOperationException($"Registration '{Entry.Id}' is already published.");

    public DriverBuilder<T> Catalog(string label, string category, string? icon = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        var d = Descriptor;
        (d.Label, d.Category, d.Icon) = (label, category, icon);
        return this;
    }
    public DriverBuilder<T> Input(DriverInput input) { Descriptor.Input = input; return this; }
    public DriverBuilder<T> Output(DriverValueKind kind) { Descriptor.OutputKind = kind; return this; }
    public DriverBuilder<T> Scope(DriverSourceScope scope) { Descriptor.Scope = scope; return this; }
    public DriverBuilder<T> Activity(PresentationActivity activity, bool liveOnly = false) {
        var d = Descriptor;
        (d.Activity, d.LiveOnly) = (activity, liveOnly);
        return this;
    }
    public DriverBuilder<T> Runtime(Func<T, SceneSurface, IDriverRuntime> factory) {
        ArgumentNullException.ThrowIfNull(factory);
        Descriptor.Factory = (d, surface) => factory((T)d, surface);
        return this;
    }
    public DriverBuilder<T> Initialize(Action<T, DriverSlot> initialize) {
        Descriptor.Initializer = (d, slot) => initialize((T)d, slot);
        return this;
    }
    public DriverBuilder<T> Stack(DriverStackSlot slot, Func<T, DriverStack> get) {
        ArgumentNullException.ThrowIfNull(get);
        DriverParameter.ValidateKey(slot.Id);
        if (slot.MaxCount is <= 0) throw new ArgumentOutOfRangeException(nameof(slot));
        var d = Descriptor;
        d.Stacks = d.Stacks.Add(slot with { Get = driver => get((T)driver) });
        return this;
    }
    public DriverBuilder<T> Transparent(string key) { Descriptor.TransparentStack = key; return this; }
    public DriverBuilder<T> Resolve(Func<T, DriverSignature> resolve) {
        Descriptor.Resolve = d => resolve((T)d);
        return this;
    }
    public DriverBuilder<T> Bypass(Func<T, bool> bypass) {
        Descriptor.Bypass = d => bypass((T)d);
        return this;
    }
    public DriverBuilder<T> Summary(Func<T, string> summary) {
        Descriptor.Summary = d => summary((T)d);
        return this;
    }
    public DriverBuilder<T> Preview(DriverPreview preview) { Descriptor.Preview = preview; return this; }
}
