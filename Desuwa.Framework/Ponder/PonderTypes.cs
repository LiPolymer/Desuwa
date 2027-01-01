using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Ponder;

/// <summary>Easing curve applied to property and pointer animations in a ponder script.</summary>
public enum PonderEasing {
    Linear,
    CubicOut,
    CubicInOut,
    SmoothStep
}

/// <summary>Which regions of the ponder window accept real user input during <see cref="PonderScript.AllowInteraction"/>.</summary>
[Flags]
public enum PonderInteractionScope {
    None = 0,
    StageOnly = 1,
    InspectorOnly = 2,
    StageAndInspector = StageOnly | InspectorOnly,
    /// <summary>Allow native editor handles enabled by ShowGizmos.</summary>
    Gizmos = 4,
    /// <summary>Allow input to embedded tools, including their controls.</summary>
    Fixtures = 8,
    /// <summary>Allow gestures on interactive teaching guides.</summary>
    Guides = 16
}

/// <summary>Preferred placement of a ponder callout relative to the stage or its anchor element.</summary>
public enum PonderTipPlacement {
    Auto,
    Top,
    Bottom,
    Left,
    Right
}

/// <summary>Registered ponder scenario attached to a <see cref="ModelRegistration"/>.</summary>
public sealed class PonderDefinition {
    readonly Action<PonderBuilder> _configure;
    internal PluginRegistry? Registry { get; set; }

    internal PonderDefinition(string id, string title, Action<PonderBuilder> configure) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(configure);
        Id = id;
        Title = title;
        _configure = configure;
    }

    public string Id { get; }
    public string Title { get; }

    /// <summary>Builds a fresh, isolated sandbox <see cref="PonderScene"/> ready for deterministic playback.</summary>
    public PonderScene Build() {
        var builder = new PonderBuilder(Id, Title, Registry);
        _configure(builder);
        return builder.Build();
    }
}

/// <summary>Freshly materialized ponder scene and compiled section timeline.</summary>
public sealed class PonderScene {
    internal PonderScene(
        string id,
        string title,
        Element root,
        Size stageSize,
        Color? stageBackground,
        IDrivable? initialInspectTarget,
        string? initialInspectTitle,
        IReadOnlyList<Type> relatedModels,
        IReadOnlyList<PonderSection> sections) {
        Id = id;
        Title = title;
        Root = root;
        StageSize = stageSize;
        StageBackground = stageBackground;
        InitialInspectTarget = initialInspectTarget;
        InitialInspectTitle = initialInspectTitle;
        RelatedModels = relatedModels;
        Sections = sections;
        TotalDuration = sections.Sum(static s => s.Duration);
    }

    public string Id { get; }
    public string Title { get; }
    public Element Root { get; }
    public Size StageSize { get; }
    public Color? StageBackground { get; }
    public IDrivable? InitialInspectTarget { get; }
    public string? InitialInspectTitle { get; }
    public IReadOnlyList<Type> RelatedModels { get; }
    public IReadOnlyList<PonderSection> Sections { get; }
    public double TotalDuration { get; }
}

/// <summary>Named chapter displayed as one segment on the ponder progress track.</summary>
public sealed class PonderSection {
    internal PonderSection(string title, IReadOnlyList<PonderStep> steps) {
        Title = title;
        Steps = steps;
        Duration = PonderStep.MeasureDuration(steps);
    }

    public string Title { get; }
    public double Duration { get; }
    internal IReadOnlyList<PonderStep> Steps { get; }
}

internal static class PonderEasingMath {
    public static double Evaluate(PonderEasing easing, double t) {
        t = Math.Clamp(t, 0, 1);
        return easing switch {
            PonderEasing.Linear => t,
            PonderEasing.CubicOut => 1 - Math.Pow(1 - t, 3),
            PonderEasing.CubicInOut => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2,
            PonderEasing.SmoothStep => t * t * (3 - 2 * t),
            _ => t
        };
    }
}
