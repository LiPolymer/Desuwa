using Desuwa.Framework.Arrangements;

namespace Desuwa.Framework.Elements;

public interface IContainer {
    ElementCollection Children { get; }
    Arrangement Arrangement { get; set; }
}
