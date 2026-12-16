using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.WebView;

public sealed partial class WebViewElement : Element {
    [ObservableProperty] public partial string Address { get; set; } = string.Empty;

    internal static Uri? ParseAddress(string address) {
        var text = address.Trim();
        int start = text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8 :
            text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;
        if (start == 0 || text.Contains('\\') || text.Any(char.IsControl))
            return null;
        var authority = text.AsSpan(start);
        int end = authority.IndexOfAny('/', '?', '#');
        if (end >= 0)
            authority = authority[..end];
        // Empty userinfo (https://@host) is still credential syntax.
        if (authority.IsEmpty || authority.Contains('@'))
            return null;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0
            ? uri : null;
    }
}

internal static class WebViewState {
    internal static void Write(WebViewElement element, JsonObject data) {
        var address = Validate(element.Address);
        if (address.Length == 0)
            data.Remove("address");
        else
            data["address"] = address;
    }

    internal static void Read(WebViewElement element, JsonObject data) {
        var address = data.ContainsKey("address") ? CorePlugin.Required<string>(data, "address") : string.Empty;
        element.Address = Validate(address);
        data.Remove("address");
    }

    static string Validate(string address) {
        var text = address.Trim();
        return text.Length == 0 || WebViewElement.ParseAddress(text) is not null
            ? text : throw new JsonException("Expected an absolute HTTP(S) address without credentials.");
    }
}
