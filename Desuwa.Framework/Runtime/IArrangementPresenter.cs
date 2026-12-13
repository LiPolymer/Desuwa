using Avalonia.Controls;

namespace Desuwa.Framework.Runtime;

public interface IArrangementPresenter : IDisposable {
    Panel Panel { get; }
    void Attach(ElementHost child);
    void Detach(ElementHost child);
}
