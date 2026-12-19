using Avalonia.Controls;
using Avalonia.Input;

namespace Desuwa.Framework.Assets;

public interface IAssetPreview : IDisposable {
    Control View { get; }
    string? Details { get; }
    event Action? DetailsChanged;
    bool CanTogglePlay => false;
    void TogglePlay() { }
    bool HandleKey(KeyEventArgs e) => false;
}
