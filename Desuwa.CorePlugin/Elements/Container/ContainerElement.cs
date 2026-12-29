using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Container;

public enum ContainerOverflow {
    Clip,
    Scroll,
    Visible
}

[Element("container", "容器", "布局")]
public sealed partial class ContainerElement : Element, IContainer {
    static readonly PropertyType<ContainerOverflow?> OverflowType = Properties.OptionalStruct(Properties.Enum(
        (ContainerOverflow.Clip, "裁剪（不显示滚动条）"),
        (ContainerOverflow.Scroll, "自动滚动"),
        (ContainerOverflow.Visible, "允许溢出（不裁剪）")));

    public ContainerElement() => Children = new ElementCollection(this);

    public ElementCollection Children { get; }

    [ModelProperty("overflow", "溢出方式", Type = nameof(OverflowType))]
    public partial ContainerOverflow? Overflow { get; set; }

    public ContainerOverflow ResolveOverflow(bool isRoot) =>
        Overflow ?? (isRoot ? ContainerOverflow.Clip : ContainerOverflow.Scroll);

    public Arrangement Arrangement {
        get;
        set {
            ArgumentNullException.ThrowIfNull(value);
            SetProperty(ref field, value);
        }
    } = new FreeArrangement();
}
