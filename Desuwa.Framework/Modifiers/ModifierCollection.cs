using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Modifiers;

public sealed class ModifierCollection : OwnedCollection<Modifier> {
    readonly Element _owner;

    internal ModifierCollection(Element owner) => _owner = owner;

    private protected override void Attach(Modifier item) {
        if (item.Owner is not null)
            throw new InvalidOperationException("A modifier instance can only be attached once.");
        item.Owner = _owner;
    }

    private protected override void Detach(Modifier item) => item.Owner = null;
}
