using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Ponder;

/// <summary>Declarative builder used inside <c>ModelBuilder.Ponder(...)</c> to assemble a sandbox stage, inspector target, and scripted sections.</summary>
public sealed class PonderBuilder {
    static readonly Size DefaultStageSize = new(440, 320);

    readonly string _id;
    readonly string _title;
    readonly List<Type> _related = [];
    readonly List<PonderSection> _sections = [];
    Element? _root;
    Size _stageSize = DefaultStageSize;
    Color? _stageBackground;
    IDrivable? _initialInspectTarget;
    string? _initialInspectTitle;

    internal PonderBuilder(string id, string title) => (_id, _title) = (id, title);

    /// <summary>Sets the isolated sandbox root element rendered in the ponder stage.</summary>
    public PonderBuilder Stage(Element root, Size? size = null, Color? background = null) {
        ArgumentNullException.ThrowIfNull(root);
        if (size is { } s && (!double.IsFinite(s.Width) || !double.IsFinite(s.Height) || s.Width <= 0 || s.Height <= 0))
            throw new ArgumentOutOfRangeException(nameof(size), "Stage size must be positive and finite.");
        _root = root;
        _stageSize = size ?? DefaultStageSize;
        _stageBackground = background;
        return this;
    }

    /// <summary>Mounts the real inspector for <paramref name="target"/> beside the stage when the ponder opens.</summary>
    public PonderBuilder Inspect(IDrivable target, string? title = null) {
        ArgumentNullException.ThrowIfNull(target);
        _initialInspectTarget = target;
        _initialInspectTitle = title;
        return this;
    }

    /// <summary>Links another registered model type in the related-ponders footer bar.</summary>
    public PonderBuilder Related<TModel>() where TModel : class, IDrivable {
        if (!_related.Contains(typeof(TModel)))
            _related.Add(typeof(TModel));
        return this;
    }

    /// <summary>Adds a named chapter to the storyboard timeline.</summary>
    public PonderBuilder Section(string title, Action<PonderScript> build) {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(build);
        var script = new PonderScript();
        build(script);
        _sections.Add(new PonderSection(title, script.BuildSteps()));
        return this;
    }

    internal PonderScene Build() {
        if (_root == null)
            throw new InvalidOperationException($"Ponder '{_id}' must call Stage(...) to provide a sandbox root element.");
        if (_sections.Count == 0)
            throw new InvalidOperationException($"Ponder '{_id}' must declare at least one Section(...).");
        return new PonderScene(
            _id,
            _title,
            _root,
            _stageSize,
            _stageBackground,
            _initialInspectTarget,
            _initialInspectTitle,
            _related.ToArray(),
            _sections.ToArray());
    }
}
