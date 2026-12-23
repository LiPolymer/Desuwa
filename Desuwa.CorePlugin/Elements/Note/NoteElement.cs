using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Note;

public sealed partial class NoteElement : Element, ITextElement {
    internal const double MinLineHeight = 8;
    internal const double MaxLineHeight = 256;

    internal static readonly ModelField<string> TitleField = new("title", "标题", string.Empty, ShowInInspector: false);
    internal static readonly ModelField<string> TextField = new("text", "内容", "在右侧属性面板编辑便签内容…", ShowInInspector: false);
    internal static readonly ModelField<bool> WrapTextField = new("wrapText", "自动换行", true, ShowInInspector: false);

    [ObservableProperty] public partial string Title { get; set; } = string.Empty;
    [ObservableProperty] public partial string Text { get; set; } = "在右侧属性面板编辑便签内容…";
    [ObservableProperty] public partial TextAlignment TextAlignment { get; set; } = TextAlignment.Left;
    [ObservableProperty] public partial bool WrapText { get; set; } = true;
    [ObservableProperty] public partial double LineHeight { get; set; }

    internal static NoteElement CreateDefault() => CardDefaults.Apply(new NoteElement(), 16, 12);
}

internal static class NoteState {
    internal static void Write(NoteElement note, JsonObject data) {
        data["textAlignment"] = note.TextAlignment switch {
            TextAlignment.Left => "left",
            TextAlignment.Center => "center",
            TextAlignment.Right => "right",
            TextAlignment.Justify => "justify",
            _ => throw new JsonException("Invalid note text alignment.")
        };
        data["lineHeight"] = ValidateLineHeight(note.LineHeight);
    }

    internal static void Read(NoteElement note, JsonObject data) {
        var alignment = CorePlugin.Required<string>(data, "textAlignment") switch {
            "left" => TextAlignment.Left,
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            "justify" => TextAlignment.Justify,
            _ => throw new JsonException("Invalid note text alignment.")
        };
        var lineHeight = ValidateLineHeight(CorePlugin.Required<double>(data, "lineHeight"));

        note.TextAlignment = alignment;
        note.LineHeight = lineHeight;
    }

    static double ValidateLineHeight(double value) =>
        value == 0 || value is >= NoteElement.MinLineHeight and <= NoteElement.MaxLineHeight
            ? value
            : throw new JsonException($"Invalid note lineHeight: {value}.");
}
