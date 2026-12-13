using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Note;

public sealed partial class NoteElement : Element, ITextElement {
    internal const double MinLineHeight = 8;
    internal const double MaxLineHeight = 256;

    [ObservableProperty] public partial string Title { get; set; } = string.Empty;
    [ObservableProperty] public partial string Text { get; set; } = "在右侧属性面板编辑便签内容…";
    [ObservableProperty] public partial TextAlignment TextAlignment { get; set; } = TextAlignment.Left;
    [ObservableProperty] public partial bool WrapText { get; set; } = true;
    [ObservableProperty] public partial double LineHeight { get; set; }

    internal static NoteElement CreateDefault() {
        var note = new NoteElement();
        note.Modifiers.Add(new BackgroundModifier());
        note.Modifiers.Add(new PaddingModifier { Left = 16, Top = 12, Right = 16, Bottom = 12 });
        return note;
    }
}

internal static class NoteState {
    internal static void Write(NoteElement note, JsonObject data) {
        data["title"] = note.Title ?? string.Empty;
        data["text"] = note.Text ?? string.Empty;
        data["textAlignment"] = note.TextAlignment switch {
            TextAlignment.Left => "left",
            TextAlignment.Center => "center",
            TextAlignment.Right => "right",
            TextAlignment.Justify => "justify",
            _ => throw new JsonException("Invalid note text alignment.")
        };
        data["wrapText"] = note.WrapText;
        data["lineHeight"] = ValidateLineHeight(note.LineHeight);
    }

    internal static void Read(NoteElement note, JsonObject data) {
        var title = CorePlugin.Required<string>(data, "title");
        var text = CorePlugin.Required<string>(data, "text");
        var alignment = CorePlugin.Required<string>(data, "textAlignment") switch {
            "left" => TextAlignment.Left,
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            "justify" => TextAlignment.Justify,
            _ => throw new JsonException("Invalid note text alignment.")
        };
        var wrap = CorePlugin.Required<bool>(data, "wrapText");
        var lineHeight = ValidateLineHeight(CorePlugin.Required<double>(data, "lineHeight"));

        note.Title = title;
        note.Text = text;
        note.TextAlignment = alignment;
        note.WrapText = wrap;
        note.LineHeight = lineHeight;
    }

    static double ValidateLineHeight(double value) =>
        value == 0 || value is >= NoteElement.MinLineHeight and <= NoteElement.MaxLineHeight
            ? value
            : throw new JsonException($"Invalid note lineHeight: {value}.");
}
