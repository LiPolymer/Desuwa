using Avalonia.Controls;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Editing;

/// <summary>An inspector tool whose real controls can be hosted without opening an OS window.</summary>
public interface IEmbeddedToolSource {
    /// <summary>A null field identifies the complete owned value.</summary>
    bool MatchesTool(IDrivable model, string? fieldId);
    /// <summary>Present a fresh panel synchronously. Disposing the result releases the editor bindings.</summary>
    IDisposable MountTool(Action<Control> present, string? fieldId = null);
}

/// <summary>Intercepts tool requests inside a sandbox. A rejected request must not open an external window.</summary>
public interface IEmbeddedToolHost {
    bool TryOpenTool(IEmbeddedToolSource source);
}

/// <summary>Stable points of interest in a tool panel, independent of its XAML names.</summary>
public interface IToolAnchorProvider {
    Control? FindAnchor(string key);
}
