using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public sealed class DriverBuilder<T> : ModelBuilder<T, DriverBuilder<T>> where T : Driver {
    bool _inputSet;
    bool _outputSet;
    bool _scopeSet;
    bool _activitySet;

    internal DriverBuilder(DriverRegistration entry) : base(entry) { }
    DriverRegistration Registration => !Entry.Published ? (DriverRegistration)Entry :
        throw new InvalidOperationException($"Registration '{Entry.Id}' is already published.");

    public DriverBuilder<T> Catalog(string label, string category, Func<Control>? icon = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        var d = Registration;
        if (!string.IsNullOrEmpty(d.Label))
            throw new InvalidOperationException($"Cannot redefine the catalog entry for '{Entry.Id}'.");
        (d.Label, d.Category, d.IconFactory) = (label, category, icon);
        return this;
    }

    /// <summary>Sets the catalog icon on an already-declared catalog entry (e.g. from <see cref="DriverAttribute"/>).</summary>
    public DriverBuilder<T> Icon(Func<Control> icon) {
        ArgumentNullException.ThrowIfNull(icon);
        var d = Registration;
        if (string.IsNullOrEmpty(d.Label))
            throw new InvalidOperationException($"Declare Catalog (or [Driver] Label/Category) before Icon on '{Entry.Id}'.");
        d.IconFactory = icon;
        return this;
    }
    public DriverBuilder<T> Input(Assets.ResourceConstraint constraint) {
        ArgumentNullException.ThrowIfNull(constraint);
        Input(DriverValueKind.Resource);
        Registration.InputConstraint = constraint;
        return this;
    }
    public DriverBuilder<T> Input(DriverInput input) {
        var d = Registration;
        if (_inputSet)
            throw new InvalidOperationException($"Cannot redefine input for '{Entry.Id}'.");
        _inputSet = true;
        d.Input = input;
        return this;
    }
    public DriverBuilder<T> Output(Assets.ResourceConstraint constraint) {
        ArgumentNullException.ThrowIfNull(constraint);
        Output(DriverValueKind.Resource);
        Registration.OutputConstraint = constraint;
        return this;
    }
    public DriverBuilder<T> Output(DriverValueKind kind) {
        var d = Registration;
        if (_outputSet)
            throw new InvalidOperationException($"Cannot redefine output for '{Entry.Id}'.");
        _outputSet = true;
        d.OutputKind = kind;
        return this;
    }
    public DriverBuilder<T> Scope(DriverSourceScope scope) {
        var d = Registration;
        if (_scopeSet)
            throw new InvalidOperationException($"Cannot redefine scope for '{Entry.Id}'.");
        _scopeSet = true;
        d.Scope = scope;
        return this;
    }
    public DriverBuilder<T> Activity(PresentationActivity activity, bool liveOnly = false) {
        var d = Registration;
        if (_activitySet)
            throw new InvalidOperationException($"Cannot redefine activity for '{Entry.Id}'.");
        _activitySet = true;
        (d.Activity, d.LiveOnly) = (activity, liveOnly);
        return this;
    }
    public DriverBuilder<T> Runtime(Func<T, DriverContext, IDriverRuntime> factory) {
        ArgumentNullException.ThrowIfNull(factory);
        var d = Registration;
        if (d.Factory != null)
            throw new InvalidOperationException($"Cannot redefine the runtime for '{Entry.Id}'.");
        d.Factory = (driver, context) => factory((T)driver, context);
        return this;
    }
    public DriverBuilder<T> Initialize(Action<T, DriverSlot> initialize) {
        ArgumentNullException.ThrowIfNull(initialize);
        var d = Registration;
        if (d.Initializer != null)
            throw new InvalidOperationException($"Cannot redefine the initializer for '{Entry.Id}'.");
        d.Initializer = (driver, slot) => initialize((T)driver, slot);
        return this;
    }
    public DriverBuilder<T> Stack(DriverStackSlot slot, Func<T, DriverStack> get) {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(get);
        ModelField.ValidateKey(slot.Id);
        if (slot.MaxCount is <= 0) throw new ArgumentOutOfRangeException(nameof(slot));
        var d = Registration;
        if (d.Stacks.Any(s => s.Id == slot.Id))
            throw new InvalidOperationException($"Duplicate stack '{slot.Id}' on '{Entry.Id}'.");
        d.Stacks = d.Stacks.Add(slot with { Get = driver => get((T)driver) });
        return this;
    }
    public DriverBuilder<T> Transparent(string key) {
        ModelField.ValidateKey(key);
        var d = Registration;
        if (d.TransparentStack != null)
            throw new InvalidOperationException($"Cannot redefine the transparent stack for '{Entry.Id}'.");
        d.TransparentStack = key;
        return this;
    }
    public DriverBuilder<T> Resolve(Func<T, DriverSignature> resolve) {
        ArgumentNullException.ThrowIfNull(resolve);
        var d = Registration;
        if (d.Resolve != null)
            throw new InvalidOperationException($"Cannot redefine signature resolution for '{Entry.Id}'.");
        d.Resolve = driver => resolve((T)driver);
        return this;
    }
    public DriverBuilder<T> Bypass(Func<T, bool> bypass) {
        ArgumentNullException.ThrowIfNull(bypass);
        var d = Registration;
        if (d.Bypass != null)
            throw new InvalidOperationException($"Cannot redefine bypass predicate for '{Entry.Id}'.");
        d.Bypass = driver => bypass((T)driver);
        return this;
    }
    public DriverBuilder<T> Summary(Func<T, string> summary) {
        ArgumentNullException.ThrowIfNull(summary);
        var d = Registration;
        if (d.Summary != null)
            throw new InvalidOperationException($"Cannot redefine summary for '{Entry.Id}'.");
        d.Summary = driver => summary((T)driver);
        return this;
    }
    public DriverBuilder<T> Preview(DriverPreview preview) {
        ArgumentNullException.ThrowIfNull(preview);
        var d = Registration;
        if (d.Preview != null)
            throw new InvalidOperationException($"Cannot redefine preview for '{Entry.Id}'.");
        d.Preview = preview;
        return this;
    }
}
