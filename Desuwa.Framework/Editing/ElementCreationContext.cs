using Avalonia.Controls;

namespace Desuwa.Framework.Editing;

public sealed class ElementCreationContext(Window owner, IServiceProvider services, CancellationToken cancellationToken) {
    public Window Owner { get; } = owner ?? throw new ArgumentNullException(nameof(owner));
    public IServiceProvider Services { get; } = services ?? throw new ArgumentNullException(nameof(services));
    public CancellationToken CancellationToken { get; } = cancellationToken;
}
