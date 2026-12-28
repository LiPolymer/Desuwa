using Avalonia.Controls;

namespace Desuwa.Framework.Plugins;

/// <summary>Navigation rail section where a host page appears.</summary>
public enum PagePlacement {
    /// <summary>Main navigation items at the top of the rail.</summary>
    Primary = 0,
    /// <summary>Utility / management items anchored at the bottom of the rail.</summary>
    Footer = 1
}

/// <summary>Context passed when creating a registered host page.</summary>
public sealed class PageContext {
    readonly Action<string> _navigate;

    public PageContext(
        IServiceProvider services,
        Window owner,
        PluginRegistry registry,
        Action<string> navigate,
        CancellationToken lifetime,
        PluginEnvironment? environment = null) {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _navigate = navigate ?? throw new ArgumentNullException(nameof(navigate));
        Lifetime = lifetime;
        Environment = environment;
    }

    public IServiceProvider Services { get; }
    public Window Owner { get; }
    public PluginRegistry Registry { get; }
    public CancellationToken Lifetime { get; }

    /// <summary>Environment for the plugin that owns this page or settings view, when available.</summary>
    public PluginEnvironment? Environment { get; }

    /// <summary>Creates a derived context scoped to another plugin's <see cref="PluginEnvironment"/>.</summary>
    public PageContext WithEnvironment(PluginEnvironment? environment) =>
        new(Services, Owner, Registry, _navigate, Lifetime, environment);

    /// <summary>Navigates the main host shell to another registered page by its qualified ID.</summary>
    public void Navigate(string pageId) => _navigate(pageId);
}

/// <summary>Registered main-window navigation page contributed by the host or a plugin.</summary>
public sealed class PageRegistration {
    internal PageRegistration(string id, string pluginId, string title) {
        Id = id;
        PluginId = pluginId;
        Title = title;
    }

    public string Id { get; }
    public string PluginId { get; }
    public string Title { get; }
    public PagePlacement Placement { get; internal set; } = PagePlacement.Primary;
    public int Order { get; internal set; } = 100;
    public bool KeepAlive { get; internal set; } = true;

    internal bool Published { get; set; }
    internal Func<bool, Control>? IconFactory { get; set; }
    internal Func<PageContext, Control>? ContentFactory { get; set; }

    public Control? CreateIcon(bool selected) => IconFactory?.Invoke(selected);

    public Control CreateContent(PageContext context) {
        ArgumentNullException.ThrowIfNull(context);
        if (ContentFactory == null)
            throw new InvalidOperationException($"Page '{Id}' has no content factory.");
        return ContentFactory(context);
    }

    internal void Prepare() {
        if (ContentFactory == null)
            throw new InvalidOperationException($"Page '{Id}' must define a content factory via Content(...).");
    }
}

/// <summary>Fluent builder for registering a main-window navigation page.</summary>
public sealed class PageBuilder {
    readonly PageRegistration _entry;

    internal PageBuilder(PageRegistration entry) => _entry = entry;

    public PageBuilder Placement(PagePlacement placement, int? order = null) {
        EnsureMutable();
        if (!Enum.IsDefined(placement))
            throw new ArgumentOutOfRangeException(nameof(placement));
        _entry.Placement = placement;
        if (order.HasValue)
            _entry.Order = order.Value;
        return this;
    }

    public PageBuilder Order(int order) {
        EnsureMutable();
        _entry.Order = order;
        return this;
    }

    public PageBuilder KeepAlive(bool keepAlive = true) {
        EnsureMutable();
        _entry.KeepAlive = keepAlive;
        return this;
    }

    public PageBuilder Icon(Func<Control> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (_entry.IconFactory != null)
            throw new InvalidOperationException($"Cannot redefine icon for page '{_entry.Id}'.");
        _entry.IconFactory = _ => factory();
        return this;
    }

    public PageBuilder Icon(Func<bool, Control> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (_entry.IconFactory != null)
            throw new InvalidOperationException($"Cannot redefine icon for page '{_entry.Id}'.");
        _entry.IconFactory = factory;
        return this;
    }

    public PageBuilder Content(Func<PageContext, Control> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (_entry.ContentFactory != null)
            throw new InvalidOperationException($"Cannot redefine content for page '{_entry.Id}'.");
        _entry.ContentFactory = factory;
        return this;
    }

    public PageBuilder Content<TControl>() where TControl : Control, new() =>
        Content(static _ => new TControl());

    void EnsureMutable() {
        if (_entry.Published)
            throw new InvalidOperationException($"Page '{_entry.Id}' is already published.");
    }
}

/// <summary>Section inside the Settings sub-navigation where a settings page appears.</summary>
public enum SettingsPagePlacement {
    /// <summary>Host-provided core settings at the top of the settings rail.</summary>
    Primary = 0,
    /// <summary>Plugin-contributed settings grouped below a divider.</summary>
    Plugin = 1,
    /// <summary>Utility / informational pages anchored at the bottom (e.g., About).</summary>
    Footer = 2
}

/// <summary>Registered settings sub-page contributed by the host or a plugin.</summary>
public sealed class SettingsPageRegistration {
    internal SettingsPageRegistration(string id, string pluginId, string title) {
        Id = id;
        PluginId = pluginId;
        Title = title;
    }

    public string Id { get; }
    public string PluginId { get; }
    public string Title { get; }
    public SettingsPagePlacement Placement { get; internal set; } = SettingsPagePlacement.Plugin;
    public int Order { get; internal set; } = 100;
    public bool KeepAlive { get; internal set; } = true;

    internal bool Published { get; set; }
    internal Func<bool, Control>? IconFactory { get; set; }
    internal Func<PageContext, Control>? ContentFactory { get; set; }

    public Control? CreateIcon(bool selected) => IconFactory?.Invoke(selected);

    public Control CreateContent(PageContext context) {
        ArgumentNullException.ThrowIfNull(context);
        if (ContentFactory == null)
            throw new InvalidOperationException($"Settings page '{Id}' has no content factory.");
        return ContentFactory(context);
    }

    internal void Prepare() {
        if (ContentFactory == null)
            throw new InvalidOperationException($"Settings page '{Id}' must define a content factory via Content(...).");
    }
}

/// <summary>Fluent builder for registering a settings sub-page.</summary>
public sealed class SettingsPageBuilder {
    readonly SettingsPageRegistration _entry;

    internal SettingsPageBuilder(SettingsPageRegistration entry) => _entry = entry;

    public SettingsPageBuilder Placement(SettingsPagePlacement placement, int? order = null) {
        EnsureMutable();
        if (!Enum.IsDefined(placement))
            throw new ArgumentOutOfRangeException(nameof(placement));
        _entry.Placement = placement;
        if (order.HasValue)
            _entry.Order = order.Value;
        return this;
    }

    public SettingsPageBuilder Order(int order) {
        EnsureMutable();
        _entry.Order = order;
        return this;
    }

    public SettingsPageBuilder KeepAlive(bool keepAlive = true) {
        EnsureMutable();
        _entry.KeepAlive = keepAlive;
        return this;
    }

    public SettingsPageBuilder Icon(Func<Control> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (_entry.IconFactory != null)
            throw new InvalidOperationException($"Cannot redefine icon for settings page '{_entry.Id}'.");
        _entry.IconFactory = _ => factory();
        return this;
    }

    public SettingsPageBuilder Icon(Func<bool, Control> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (_entry.IconFactory != null)
            throw new InvalidOperationException($"Cannot redefine icon for settings page '{_entry.Id}'.");
        _entry.IconFactory = factory;
        return this;
    }

    public SettingsPageBuilder Content(Func<PageContext, Control> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (_entry.ContentFactory != null)
            throw new InvalidOperationException($"Cannot redefine content for settings page '{_entry.Id}'.");
        _entry.ContentFactory = factory;
        return this;
    }

    public SettingsPageBuilder Content<TControl>() where TControl : Control, new() =>
        Content(static _ => new TControl());

    void EnsureMutable() {
        if (_entry.Published)
            throw new InvalidOperationException($"Settings page '{_entry.Id}' is already published.");
    }
}
