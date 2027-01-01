using System.Collections.Immutable;
using System.ComponentModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

public abstract class DriverModel : ModelNode {
    private protected DriverModel() { }
    internal override ModelNode? ParentNode => ParentCollection?.Model;
    internal override void NotifyChild() => Drivers.Notify(false);
    internal abstract Driver? Operation { get; }
    internal abstract DriverStackCollection? ParentCollection { get; }

    protected override void OnPropertyChanging(PropertyChangingEventArgs e) {
        Drivers.BeforeChange(this, e);
        base.OnPropertyChanging(e);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e) {
        base.OnPropertyChanged(e);
        Drivers.Notify(e.PropertyName == nameof(Driver.IsEnabled));
    }
}

/// <summary>
/// Base class for driver operations. Plugin-defined drivers must be created via
/// <see cref="DriverRegistration.Create()"/> or <see cref="PluginRegistry.Create{T}()"/>
/// so <see cref="SourceId"/>, parameter metadata, and container stacks are bound.
/// </summary>
public abstract partial class Driver : DriverModel {
    DriverRegistration? _registration;
    Dictionary<string, DriverStack>? _containers;
    List<IDriverParts>? _parts;
    IReadOnlyList<ModelField>? _fields;
    Dictionary<string, DriverPart>? _byPath;

    public Guid Id { get; internal set; } = Guid.NewGuid();
    /// <summary>Registered operation ID, or empty if this plugin driver was constructed without binding.</summary>
    public string SourceId { get; private protected set; } = string.Empty;
    public virtual Guid? VariableId => null;
    [ObservableProperty] public partial bool IsEnabled { get; set; } = true;
    [ObservableProperty] public partial string? Name { get; set; }
    public DriverStack? Parent { get; internal set; }
    internal override Driver Operation => this;
    internal override DriverStackCollection? ParentCollection => Parent?.Owner;

    internal void Bind(DriverRegistration registration) {
        ArgumentNullException.ThrowIfNull(registration);
        if (_registration != null || this is VariableDriver or MissingDriver || SourceId.Length != 0)
            throw new InvalidOperationException($"Driver '{GetType().Name}' is already bound to '{SourceId}'.");
        if (!registration.ModelType.IsInstanceOfType(this))
            throw new ArgumentException($"Driver '{GetType().Name}' does not match registration '{registration.Id}' ({registration.ModelType.Name}).", nameof(registration));
        SourceId = registration.Id;
        _registration = registration;
        _fields = null;
        foreach (var slot in registration.Stacks) AddContainer(slot.Id, slot.Get(this));
    }

    internal void AddContainer(string key, DriverStack stack) {
        stack.Attach(Drivers);
        (_containers ??= new(StringComparer.Ordinal)).Add(key, stack);
    }

    public IEnumerable<KeyValuePair<string, DriverStack>> Containers => _containers ?? Enumerable.Empty<KeyValuePair<string, DriverStack>>();

    public IEnumerable<KeyValuePair<string, DriverStack>> Stacks {
        get {
            foreach (var pair in Drivers) yield return pair;
            foreach (var pair in Containers)
                if (pair.Value.Operations.Count != 0) yield return pair;
            if (_parts == null) yield break;
            foreach (var group in _parts)
                foreach (var part in group.Models)
                    foreach (var (key, stack) in part.Drivers)
                        yield return new(part.Path(key), stack);
        }
    }

    protected DriverParts<T> CreateParts<T>(string key) where T : DriverPart {
        ModelField.ValidateKey(key);
        if (_parts?.Any(p => p.Key == key) == true) throw new ArgumentException("Duplicate local collection.", nameof(key));
        var parts = new DriverParts<T>(this, key);
        (_parts ??= []).Add(parts);
        return parts;
    }

    internal void PartsChanged() {
        _fields = null;
        _byPath = null;
        Drivers.Notify(true);
    }

    public IReadOnlyList<ModelField> GetFields() {
        if (_fields != null) return _fields;
        var fields = _registration?.Parameters ?? [];
        if (_parts == null) return _fields = fields;
        var all = fields.ToBuilder();
        _byPath = new(StringComparer.Ordinal);
        foreach (var group in _parts) {
            foreach (var part in group.Models) {
                _byPath.Add(part.Prefix, part);
                foreach (var field in part.Fields) all.Add(field with { Id = part.Path(field.Id) });
            }
        }
        return _fields = all.ToImmutable();
    }

    DriverStackCollection Resolve(ref string key) {
        int split = key.LastIndexOf('/');
        if (split < 0 || _parts == null) return Drivers;
        GetFields();
        var part = _byPath![key[..split]];
        key = key[(split + 1)..];
        return part.Drivers;
    }

    public DriverStack GetStack(string key) => _containers?.GetValueOrDefault(key) ?? Resolve(ref key).For(key);
    public ImmutableList<Driver> Stack(string key) => _containers?.GetValueOrDefault(key)?.Operations ?? Resolve(ref key).Get(key);
}

public sealed class VariableDriver : Driver {
    Guid _variableId;
    public VariableDriver(Guid variableId) {
        SourceId = DriverSources.Variable;
        _variableId = variableId;
    }
    public override Guid? VariableId => _variableId;
    internal DriverValueKind? PortKind { get; init; }
    internal void RemapVariableId(Guid newId) => _variableId = newId;
}

public sealed class MissingDriver : Driver {
    public MissingDriver(string sourceId, JsonObject state) => (SourceId, State) = (sourceId, state);
    public JsonObject State { get; }
}

/// <summary>Plugin-owned data, addressed within an operation by stable key, never by list position.</summary>
public abstract class DriverPart : DriverModel {
    protected DriverPart(string key) {
        ModelField.ValidateKey(key);
        Key = key;
    }
    public string Key { get; }
    internal IDriverParts? Group { get; set; }
    internal IDriverParts? Home { get; set; }
    internal override Driver? Operation => Group?.Owner;
    internal override DriverStackCollection? ParentCollection => Operation?.Drivers;
    internal List<ModelField> Fields { get; } = [];
    internal string Prefix => Group != null ? $"{Group.Key}/{Key}" : throw new InvalidOperationException("Detached part.");
    // Home is immutable after the first attachment. Parameter reads reuse these paths every frame.
    Dictionary<string, string>? _paths;
    public string Path(string field) {
        if (Group == null) throw new InvalidOperationException("Detached part.");
        _paths ??= new(StringComparer.Ordinal);
        if (!_paths.TryGetValue(field, out var path))
            _paths.Add(field, path = $"{Group.Key}/{Key}/{field}");
        return path;
    }

    protected void Field<T>(ModelField<T> field, Func<T> read, Action<T> write) {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        field.Validate();
        if (Group != null || Fields.Any(p => p.Id == field.Id)) throw new InvalidOperationException("Register unique fields before attachment.");
        Fields.Add(field with {
            TypedGetter = _ => read(),
            TypedSetter = (_, value) => write(value),
            Visible = field.Visible == null ? null : _ => field.Visible(this),
            Active = field.Active == null ? null : _ => field.Active(this),
            Persist = field.Persist == null ? null : _ => field.Persist(this),
            UseSlotUnits = field.UseSlotUnits == null ? null : _ => field.UseSlotUnits(this)
        });
    }
}

internal interface IDriverParts {
    Driver Owner { get; }
    string Key { get; }
    IEnumerable<DriverPart> Models { get; }
}

public sealed class DriverParts<T> : IDriverParts where T : DriverPart {
    internal DriverParts(Driver owner, string key) => (Owner, Key) = (owner, key);
    public Driver Owner { get; }
    public string Key { get; }
    IEnumerable<DriverPart> IDriverParts.Models => Items;
    public ImmutableList<T> Items {
        get;
        set {
            ArgumentNullException.ThrowIfNull(value);
            if (field == value) return;
            HashSet<string> keys = new(StringComparer.Ordinal);
            foreach (var part in value) {
                if (!keys.Add(part.Key) || part.Home != null && part.Home != this)
                    throw new InvalidOperationException("Duplicate or attached driver part.");
                if (part.Group == null && DriverTree.Walk(part.Drivers).Contains(Owner))
                    throw new InvalidOperationException("A part cannot contain its owner.");
            }
            Owner.Drivers.BeforeChange(this, new(nameof(Items)));
            foreach (var old in field) old.Group = null;
            field = value;
            foreach (var part in value) part.Home = part.Group = this;
            Owner.PartsChanged();
        }
    } = [];
}
