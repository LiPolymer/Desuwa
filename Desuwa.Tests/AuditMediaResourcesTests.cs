using Avalonia.Skia;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class AuditMediaResourcesTests {
    // 1x1 transparent PNG
    static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    static bool _skiaInitialized;

    static void EnsureSkia() {
        if (_skiaInitialized) return;
        SkiaPlatform.Initialize();
        _skiaInitialized = true;
    }

    [Fact]
    public async Task ImageResourceServiceDisposeHandlesMultipleActivePlayersAndRejectsFurtherOpens() {
        EnsureSkia();
        var registry = TestRegistry.CreateCore();
        using var scope = registry.CreateServiceScope(ServiceScope.Scene);
        var images = (IImageResourceService)scope.GetService(typeof(IImageResourceService))!;

        var first = ResourceReference.Publish(TinyPng, "first.png", new(Traits: ["image"]));
        var second = ResourceReference.Publish(TinyPng, "second.png", new(Traits: ["image"]));

        var p1 = await images.OpenAsync(first);
        var p2 = await images.OpenAsync(second);
        var p3 = await images.OpenAsync(first);

        Assert.NotNull(p1);
        Assert.NotNull(p2);
        Assert.NotNull(p3);

        scope.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await images.OpenAsync(first));
    }
}
