using System.ComponentModel;

namespace Desuwa.Framework.Plugins;

/// <summary>Application-wide presentation preferences. Neither changes content semantics or grants permissions.</summary>
public interface IExperienceSettings : INotifyPropertyChanged {
    /// <summary>Expand advanced authoring options by default.</summary>
    bool PowerMode { get; }

    /// <summary>Show developer diagnostics and internal identifiers.</summary>
    bool DevMode { get; }
}
