using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Note;

public sealed partial class NoteElement : Element, ITextElement {
    internal const double MinLineHeight = 8;
    internal const double MaxLineHeight = 256;

    internal static readonly ModelField<string> TitleField = new(
        "title", "标题", Properties.Text.WithPlaceholder("可选标题"), string.Empty);
    internal static readonly ModelField<string> TextField = new(
        "text", "内容", Properties.Text.WithMultiline(), "在右侧属性面板编辑便签内容…");
    internal static readonly ModelField<TextAlignment> TextAlignmentField = new(
        "textAlignment", "文本对齐", CoreProperties.TextAlignment, TextAlignment.Left);
    internal static readonly ModelField<bool> WrapTextField = new(
        "wrapText", "自动换行", Properties.Boolean, true);
    internal static readonly ModelField<double> LineHeightField = new(
        "lineHeight", "行高（DIP）",
        Properties.Number.WithRange(0, MaxLineHeight)
            .WithValidator(static v => v == 0 || v is >= MinLineHeight and <= MaxLineHeight)
            .WithUnit("DIP"),
        0.0);

    [ObservableProperty] public partial string Title { get; set; } = string.Empty;
    [ObservableProperty] public partial string Text { get; set; } = "在右侧属性面板编辑便签内容…";
    [ObservableProperty] public partial TextAlignment TextAlignment { get; set; } = TextAlignment.Left;
    [ObservableProperty] public partial bool WrapText { get; set; } = true;
    [ObservableProperty] public partial double LineHeight { get; set; }

    internal static NoteElement CreateDefault() => CardDefaults.Apply(new NoteElement(), 16, 12);
}
