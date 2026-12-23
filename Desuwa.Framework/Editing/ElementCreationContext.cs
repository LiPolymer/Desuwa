using Avalonia.Controls;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public sealed class ElementCreationContext(Window owner, IServiceProvider services, CancellationToken lifetime) : IPluginContext {
    public Window Owner { get; } = owner ?? throw new ArgumentNullException(nameof(owner));
    public IServiceProvider Services { get; } = services ?? throw new ArgumentNullException(nameof(services));
    public CancellationToken Lifetime { get; } = lifetime;
}
