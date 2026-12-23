using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Arrangements;

public abstract partial class Placement : ModelNode {
    public virtual PresentationActivity Activity => PresentationActivity.Static;
}
