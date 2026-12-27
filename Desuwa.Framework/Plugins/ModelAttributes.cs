namespace Desuwa.Framework.Plugins;

/// <summary>Declares the stable local registration ID for an <see cref="OwnedModel"/> type.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ModelAttribute(string id) : Attribute {
    public string Id { get; } = id;
}

/// <summary>
/// Declares the stable local registration ID and optional catalog metadata for an <see cref="Elements.Element"/> type.
/// Enables <c>builder.Element&lt;T&gt;()</c> and <c>builder.Element&lt;T, TView&gt;()</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ElementAttribute : Attribute {
    public ElementAttribute(string id, string? name = null, string? category = null) {
        Id = id;
        Name = name;
        Category = category;
    }

    public string Id { get; }
    public string? Name { get; init; }
    public string? Category { get; init; }
}

/// <summary>
/// Declares the stable local registration ID and optional catalog name for an <see cref="Arrangements.Arrangement"/> type.
/// Enables <c>builder.Arrangement&lt;T&gt;()</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ArrangementAttribute : Attribute {
    public ArrangementAttribute(string id, string? name = null) {
        Id = id;
        Name = name;
    }

    public string Id { get; }
    public string? Name { get; init; }
}

/// <summary>
/// Declares the stable local registration ID and optional catalog metadata for a <see cref="Modifiers.Modifier"/> type.
/// Enables <c>builder.Modifier&lt;T&gt;()</c> and <c>builder.Modifier&lt;T, TRuntime&gt;()</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ModifierAttribute : Attribute {
    public ModifierAttribute(string id, string? name = null, string? category = null) {
        Id = id;
        Name = name;
        Category = category;
    }

    public string Id { get; }
    public string? Name { get; init; }
    public string? Category { get; init; }
}

/// <summary>
/// Declares the stable local registration ID and optional catalog metadata for a <see cref="Driving.Driver"/> type.
/// Enables <c>builder.Driver&lt;T&gt;()</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class DriverAttribute : Attribute {
    public DriverAttribute(string id, string? label = null, string? category = null) {
        Id = id;
        Label = label;
        Category = category;
    }

    public string Id { get; }
    public string? Label { get; init; }
    public string? Category { get; init; }
}

/// <summary>
/// Marks a fixed <see cref="OwnedModel"/> or <see cref="OwnedSlot{T}"/> property for automatic child schema registration.
/// When applied to a <c>partial</c> getter-only property, the source generator also emits lazy ownership initialization.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public sealed class OwnedAttribute(string? id = null) : Attribute {
    public string? Id { get; init; } = id;
}

/// <summary>
/// Marks an <see cref="OwnedList{T}"/> property for automatic owned-collection schema registration.
/// When applied to a <c>partial</c> getter-only property, the source generator also emits lazy initialization.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public sealed class OwnedCollectionAttribute(string? id = null) : Attribute {
    public string? Id { get; init; } = id;
}
