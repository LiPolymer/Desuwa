using System.ComponentModel;

namespace Desuwa.Framework.Plugins;

/// <summary>Application-wide presentation preferences. Neither changes content semantics or grants permissions.</summary>
public interface IExperienceSettings : INotifyPropertyChanged {
    /// <summary>Show detailed creator-facing information such as live driver evaluations, element geometry, and scene dependencies.</summary>
    bool PowerMode { get; }

    /// <summary>Show developer diagnostics and internal identifiers.</summary>
    bool DevMode { get; }
}
