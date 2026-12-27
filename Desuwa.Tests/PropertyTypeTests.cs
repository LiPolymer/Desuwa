using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;

namespace Desuwa.Tests;

public sealed class PropertyTypeTests {
    enum SampleMode {
        Normal,
        Multiply,
        SoftLight
    }

    sealed record SamplePayload(string Tag, int Count);

    [Fact]
    public void NumericTypes_EnforceRangeClampStepScaleAndValidation() {
        var ratio = Properties.Ratio;
        var numHints = ratio.Hints.Number;
        Assert.NotNull(numHints);
        Assert.Equal(0.0, numHints.Min);
        Assert.Equal(1.0, numHints.Max);
        Assert.Equal(100.0, numHints.DisplayScale);
        Assert.Equal(1.0, ratio.Normalize(1.5));
        Assert.Equal(0.0, ratio.Normalize(-0.5));
        Assert.False(ratio.IsValid(double.NaN));
        Assert.False(ratio.IsValid(double.PositiveInfinity));
        Assert.True(ratio.IsValid(0.42));

        var custom = Properties.Number
            .WithRange(10, 50, clamp: true)
            .WithStep(2.5, largeStep: 10, dragStep: 0.5)
            .WithDisplayScale(10)
            .WithUnit("px");

        var num = custom.Hints.Number!;
        Assert.Equal(10, num.Min);
        Assert.Equal(50, num.Max);
        Assert.Equal(2.5, num.Step);
        Assert.Equal(10, num.LargeStep);
        Assert.Equal(0.5, num.DragStep);
        Assert.Equal(10, num.DisplayScale);
        Assert.Equal("px", num.Unit);
        Assert.Equal(50, custom.Normalize(99));
        Assert.Equal(10, custom.Normalize(-5));
        Assert.False(custom.IsValid(9));
        Assert.True(custom.IsValid(25));

        var integer = Properties.Integer.WithRange(1, 5, clamp: true);
        Assert.Equal(5, integer.Normalize(99));
        Assert.Equal(1, integer.Normalize(0));
        Assert.True(integer.IsValid(3));
        Assert.False(integer.IsValid(6));

        var encoded = custom.Encode(33.5);
        Assert.Equal(33.5, custom.Decode(encoded));
    }

    [Fact]
    public void EnumType_UsesCamelCaseJsonAndRejectsUnknownValues() {
        var modeType = Properties.Enum<SampleMode>(
            (SampleMode.Normal, "正常"),
            (SampleMode.Multiply, "正片叠底"),
            (SampleMode.SoftLight, "柔光"));

        var encoded = modeType.Encode(SampleMode.SoftLight);
        Assert.Equal("softLight", encoded?.GetValue<string>());
        Assert.Equal(SampleMode.SoftLight, modeType.Decode(encoded));

        Assert.Equal("normal", modeType.Encode(SampleMode.Normal)?.GetValue<string>());
        Assert.ThrowsAny<JsonException>(() => modeType.Decode(JsonValue.Create("nonExistent")));
    }

    [Fact]
    public void OptionalAndOptionalStruct_RoundtripNullAndValues() {
        var optRef = Properties.Optional(Properties.Custom(
            new PropertyCodec<SamplePayload>(
                p => new JsonObject { ["tag"] = p.Tag, ["count"] = p.Count },
                n => {
                    var obj = n!.AsObject();
                    return new SamplePayload(obj["tag"]!.GetValue<string>(), obj["count"]!.GetValue<int>());
                })));

        Assert.Null(optRef.Decode(optRef.Encode(null)));
        var payload = new SamplePayload("hero", 7);
        Assert.Equal(payload, optRef.Decode(optRef.Encode(payload)));

        var modeType = Properties.Enum<SampleMode>(
            (SampleMode.Normal, "正常"),
            (SampleMode.Multiply, "正片叠底"),
            (SampleMode.SoftLight, "柔光"));
        var optStruct = Properties.OptionalStruct(modeType);

        Assert.Null(optStruct.Decode(optStruct.Encode(null)));
        Assert.Equal(SampleMode.Multiply, optStruct.Decode(optStruct.Encode(SampleMode.Multiply)));
    }

    [Fact]
    public void FileProperty_RoundtripsExternalAndManagedJson_AndSupportsReferenceAdapter() {
        var imageSlot = TestRegistry.CreateImageSlot();
        var fileType = Properties.File(imageSlot);
        Assert.True(fileType.HasReferences);
        Assert.False(fileType.SupportsSignal);

        // Null
        Assert.Null(fileType.Decode(fileType.Encode(null)));

        // External -> $file
        var external = new FileReference.External(@"C:\media\bg.png");
        var extJson = fileType.Encode(external)!.AsObject();
        Assert.Equal(@"C:\media\bg.png", extJson["$file"]!.GetValue<string>());
        Assert.Equal(external, fileType.Decode(extJson));

        // Managed -> $asset + extension
        var oldAssetId = new AssetId(Guid.NewGuid());
        var managed = new FileReference.Managed(oldAssetId, ".png");
        var managedJson = fileType.Encode(managed)!.AsObject();
        Assert.Equal(oldAssetId.Value, Guid.Parse(managedJson["$asset"]!.GetValue<string>()));
        Assert.Equal(".png", managedJson["extension"]!.GetValue<string>());
        Assert.Equal(managed, fileType.Decode(managedJson));

        // ReferenceAdapter extraction
        var refs = new List<ContentReference>();
        fileType.References!.Collect(managed, refs.Add);
        var hit = Assert.Single(refs);
        Assert.Equal(ReferenceKind.File, hit.Kind);
        Assert.Equal(oldAssetId, hit.AssetId);
        Assert.Equal(managed, hit.File);
        Assert.Equal(imageSlot, hit.FileSlotType);

        // ReferenceAdapter file remapping (Properties.File remaps via RemapFiles, not RemapIds)
        Assert.NotNull(fileType.References.RemapFiles);
        var fileRemapped = fileType.References.RemapFiles!(managed, _ => external);
        Assert.Equal(external, fileRemapped);

        // Invalid JSON rejected
        Assert.ThrowsAny<JsonException>(() => fileType.Decode(new JsonObject { ["unknown"] = true }));
    }

    [Fact]
    public void AssetAndRefProperties_RoundtripAndExtractReferences() {
        var assetType = Properties.Asset("cover");
        var id1 = new AssetId(Guid.NewGuid());

        Assert.Null(assetType.Decode(assetType.Encode(null)));
        var json = assetType.Encode(id1);
        Assert.Equal(id1, assetType.Decode(json));

        var refs = new List<ContentReference>();
        assetType.References!.Collect(id1, refs.Add);
        var hit = Assert.Single(refs);
        Assert.Equal(ReferenceKind.Asset, hit.Kind);
        Assert.Equal(id1, hit.AssetId);

        // PrefabRef & VariableRef support Collect + RemapIds.
        var oldId = Guid.NewGuid();
        var newId = Guid.NewGuid();
        foreach (var refType in new[] { Properties.PrefabRef, Properties.VariableRef }) {
            Assert.Equal(oldId, refType.Decode(refType.Encode(oldId)));
            Assert.Equal(Guid.Empty, refType.Decode(refType.Encode(Guid.Empty)));
            var idRefs = new List<ContentReference>();
            refType.References!.Collect(oldId, idRefs.Add);
            Assert.Equal(oldId, Assert.Single(idRefs).TargetId);
            Assert.Equal(newId, refType.References.RemapIds!(oldId, id => id == oldId ? newId : null));
        }
    }
}
