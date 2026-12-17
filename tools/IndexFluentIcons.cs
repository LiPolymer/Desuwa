#:project ../Desuwa.CorePlugin/Desuwa.CorePlugin.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

using Avalonia.Platform;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using SkiaSharp;

// Run `dotnet tools/IndexFluentIcons.cs` after upgrading FluentIcons.
// Use the package's own LTR glyph mapping, not Microsoft's standalone TTF codepoints.
var assets = new StandardAssetLoader();
var fonts = new Dictionary<IconSize, SKTypeface>();
try {
    foreach (var size in Enum.GetValues<IconSize>()) {
        if (size == IconSize.Resizable)
            continue;
        var uri = new Uri($"avares://FluentIcons.Resources.Avalonia/Assets/FluentSystemIcons-{size}.otf");
        using var stream = assets.Open(uri);
        fonts.Add(size, SKTypeface.FromStream(stream) ?? throw new InvalidDataException(uri.ToString()));
    }

    using var index = new StreamWriter("tools/FluentIcons.tsv") { NewLine = "\n" };
    index.WriteLine("Icon\tRegular\tFilled\tIconSize (default: Size20)");
    var source = new GlyphSource();
    foreach (var name in Enum.GetNames<Icon>().Order(StringComparer.Ordinal)) {
        source.Icon = Enum.Parse<Icon>(name);
        int regular = source.Codepoint(IconVariant.Regular), filled = source.Codepoint(IconVariant.Filled);
        var sizes = string.Join(',', fonts.Where(pair => pair.Value.ContainsGlyph(regular) && pair.Value.ContainsGlyph(filled))
            .Select(pair => pair.Key));
        index.WriteLine($"{name}\tU+{regular:X}\tU+{filled:X}\t{(sizes.Length == 0 ? "unavailable" : sizes)}");
    }
} finally {
    foreach (var font in fonts.Values)
        font.Dispose();
}

sealed class GlyphSource : FluentIconSource {
    public int Codepoint(IconVariant variant) {
        IconVariant = variant;
        return char.ConvertToUtf32(IconText, 0);
    }
}
