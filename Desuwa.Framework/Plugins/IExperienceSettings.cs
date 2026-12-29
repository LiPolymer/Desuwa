using System.ComponentModel;

namespace Desuwa.Framework.Plugins;

/// <summary>Application-wide presentation preferences. Neither changes content semantics or grants permissions.</summary>
public interface IExperienceSettings : INotifyPropertyChanged {
    /// <summary>Show detailed creator-facing information such as live driver evaluations, element geometry, and scene dependencies.</summary>
    bool PowerMode { get; }

    /// <summary>Show developer diagnostics and internal identifiers.</summary>
    bool DevMode { get; }
}

/// <summary>Optional presentation-mode gate for declarative UI extensions such as Gizmos.</summary>
[Flags]
public enum ExperienceRequirement {
    None = 0,
    PowerMode = 1,
    DevMode = 2
}

public static class ExperienceRequirementExtensions {
    public static bool IsSatisfiedBy(this ExperienceRequirement requirement, IExperienceSettings? settings) {
        if (requirement == ExperienceRequirement.None)
            return true;
        if (settings == null)
            return false;
        if (requirement.HasFlag(ExperienceRequirement.PowerMode) && !settings.PowerMode)
            return false;
        if (requirement.HasFlag(ExperienceRequirement.DevMode) && !settings.DevMode)
            return false;
        return true;
    }
}
