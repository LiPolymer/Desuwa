using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Note;

[Element("note", "便签", "文本")]
public sealed partial class NoteElement : Element, ITextElement {
    internal const double MinLineHeight = 8;
    internal const double MaxLineHeight = 256;

    static readonly PropertyType<double> LineHeightType = Properties.Number.WithRange(0, MaxLineHeight)
        .WithValidator(static v => v == 0 || v is >= MinLineHeight and <= MaxLineHeight)
        .WithUnit("DIP");

    [ModelProperty("title", "标题", Placeholder = "可选标题")]
    public partial string Title { get; set; } = string.Empty;
    [ModelProperty("text", "内容", Multiline = true)]
    public partial string Text { get; set; } = "在右侧属性面板编辑便签内容…";
    [ModelProperty("textAlignment", "文本对齐", Type = "CoreProperties.TextAlignment")]
    public partial TextAlignment TextAlignment { get; set; } = TextAlignment.Left;
    [ModelProperty("wrapText", "自动换行")]
    public partial bool WrapText { get; set; } = true;
    [ModelProperty("lineHeight", "行高（DIP）", Type = nameof(LineHeightType))]
    public partial double LineHeight { get; set; }

    internal static NoteElement CreateDefault() => CardDefaults.Apply(new NoteElement(), 16, 12);
}
