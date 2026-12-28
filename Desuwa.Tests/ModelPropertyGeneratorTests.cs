using System.ComponentModel.DataAnnotations;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Calendar;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.NowPlaying;
using Desuwa.CorePlugin.Elements.Pattern;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Motion;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public enum SampleGenMode {
    [Display(Name = "阿尔法")]
    Alpha,
    [Display(Name = "贝塔")]
    Beta,
    Gamma
}

public abstract partial class GenBaseModel : Modifier {
    [ModelProperty("Base Opacity", PropertyKind.Ratio, Drivable = true)]
    public partial double BaseOpacity { get; set; } = 0.8;

    partial void OnBaseOpacityChanged(double value) => BaseChangeCount++;
    public int BaseChangeCount { get; private set; }
}

public sealed partial class GenDerivedModel : GenBaseModel {
    static readonly PropertyType<double> CustomScaleType =
        Properties.Number.WithRange(0.1, 4.0).WithStep(0.1).WithUnit("×");
    static readonly DriverSlot AngleSlot = DriverSlot.Number("angle", "Angle", -180, 180, "°", clamp: false);

    public int AngleChangedCount { get; private set; }
    public double LastAngleChanging { get; private set; }
    public bool ShowDetail => Mode != SampleGenMode.Alpha;
    bool IsBeta() => Mode == SampleGenMode.Beta;
    static bool IsGamma(GenDerivedModel m) => m.Mode == SampleGenMode.Gamma;

    [ModelProperty("angle", "角度", PropertyKind.Angle, Min = -180, Max = 180, Clamp = false,
        Step = 1, DragStep = 0.5, Format = "0.#", Drivable = true, Slot = nameof(AngleSlot))]
    public partial double Angle { get; set; }

    [ModelProperty(Default = 1.5, Type = nameof(CustomScaleType))]
    public partial double Scale { get; set; }

    [ModelProperty("Offset", PropertyKind.Vector2)]
    public partial Vector Offset { get; set; } = new(0.5, 0.25);

    [ModelProperty("tint", "Tint", PropertyKind.Color)]
    public partial Color Tint { get; set; } = Color.FromArgb(255, 10, 20, 30);

    [ModelProperty("mode", "Mode")]
    public partial SampleGenMode Mode { get; set; } = SampleGenMode.Alpha;

    [ModelProperty("title", "Title", NonEmpty = true, Placeholder = "Enter title")]
    public partial string Title { get; set; } = "Hello";

    [ModelProperty("notes", "Notes", Multiline = true)]
    public partial string Notes { get; set; } = string.Empty;

    [ModelProperty("count", "Count", Min = 0, Max = 10, Step = 1)]
    public partial int Count { get; set; } = 3;

    [ModelProperty("detail", "Detail", Advanced = true, Visible = nameof(ShowDetail))]
    public partial string Detail { get; set; } = "d";

    [ModelProperty("betaOnly", "Beta Only", Active = nameof(IsBeta))]
    public partial double BetaOnly { get; set; } = 2.0;

    [ModelProperty("gammaOnly", "Gamma Only", When = nameof(IsGamma))]
    public partial bool GammaOnly { get; set; }

    [ModelProperty("optionalSize", "Optional Size", Min = 1, Max = 100)]
    public partial double? OptionalSize { get; set; }

    [ModelProperty("optionalNote", "Optional Note")]
    public partial string? OptionalNote { get; set; }

    partial void OnAngleChanging(double value) => LastAngleChanging = value;
    partial void OnAngleChanged(double value) => AngleChangedCount++;
}

[Model("gen-child")]
public sealed partial class GenChildModel : OwnedModel {
    [ModelProperty("值", Min = 0, Max = 100)]
    public partial double Value { get; set; } = 10;
}

[Element("gen-owned-elem", "测试组件", "测试")]
public sealed partial class GenOwnedElement : Element {
    [Owned]
    public partial GenChildModel Primary { get; }

    [Owned("alt")]
    public partial OwnedSlot<GenChildModel> Secondary { get; }

    [OwnedCollection]
    public partial OwnedList<GenChildModel> Items { get; }
}

public sealed partial class GenTestElement : Element {
    [ModelProperty("caption", "Caption", Advanced = true, ShowInInspector = false)]
    public partial string Caption { get; set; } = "cap";
}

public sealed partial class GenGenericDriver<T> : Driver {
    public bool DynamicUnits => Amount > 0;

    [ModelProperty("amount", "幅度", PropertyKind.Number, Drivable = true,
        Min = -10, Max = 10, MinAmount = -50, MaxAmount = 50, DefaultAmount = 5,
        UseSlotUnitsWhen = nameof(DynamicUnits))]
    public partial double Amount { get; set; } = 1.0;

    [ModelProperty("alwaysUnits", "固定单位", PropertyKind.Number, UseSlotUnits = true)]
    public partial double AlwaysUnits { get; set; } = 2.0;

    [ModelProperty("delayMs", "延迟", PropertyKind.Integer, Min = 0, Max = 1000, Step = 10, DragStep = 2.5)]
    public partial int DelayMs { get; set; } = 100;

    [ModelProperty("optWidth", "可选宽度", PropertyKind.Length, Min = 1, Max = 2000, EnabledDefault = 128)]
    public partial double? OptWidth { get; set; }

    [ModelProperty("tag", "标签", NotifyAlso = [nameof(TagDisplay)])]
    public partial string Tag { get; set; } = "init";

    public string TagDisplay => $"[{Tag}]";
    public (string Old, string New)? LastTagChanging { get; private set; }
    public (string Old, string New)? LastTagChanged { get; private set; }

    partial void OnTagChanging(string oldValue, string newValue) => LastTagChanging = (oldValue, newValue);
    partial void OnTagChanged(string oldValue, string newValue) => LastTagChanged = (oldValue, newValue);
}

[Arrangement("gen-arr", "测试布局")]
public sealed partial class GenTestArrangement : Arrangement {
    [ModelProperty("spacing", "间距", PropertyKind.Length)]
    public partial double Spacing { get; set; } = 8;
}

public sealed class ModelPropertyGeneratorTests {
    sealed class GenTestPlugin : IPlugin {
        public string Id => "test.gen";
        public void Register(PluginBuilder builder) {
            builder.Modifier<GenDerivedModel>("derived");
            builder.Element<GenTestElement>("elem")
                .Editor(GenTestElement.CaptionField, static (_, _) => new Avalonia.Controls.TextBlock { Text = "custom-editor" });
            builder.Model<GenChildModel>();
            builder.Element<GenOwnedElement, Avalonia.Controls.Border>()
                .Icon(static () => new Avalonia.Controls.Border());
            builder.Driver<GenGenericDriver<double>>("gen-generic-num")
                .Catalog("泛型测试", "测试")
                .Output(DriverValueKind.Number)
                .Runtime(static (_, _) => new DummyDriverRuntime());
            builder.Arrangement<GenTestArrangement>()
                .Presenter(static _ => new DummyPresenter());
        }
    }

    sealed class DummyPresenter : Desuwa.Framework.Runtime.IArrangementPresenter {
        public Avalonia.Controls.Panel Panel { get; } = new Avalonia.Controls.Canvas();
        public void Attach(Desuwa.Framework.Runtime.ElementHost child) { }
        public void Detach(Desuwa.Framework.Runtime.ElementHost child) { }
        public void Dispose() { }
    }

    sealed class DummyDriverRuntime : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return DriverValue.FromNumber(0);
        }
        public void Dispose() { }
    }

    sealed class FakeDriverValues(IDrivable model, Dictionary<string, DriverValue>? overrides = null) : IDriverValues {
        public IDrivable? Model => model;
        public bool HasDrivers => overrides is { Count: > 0 };
        public bool Suspended { get; set; }
        public double GetNumber(string slotId, double baseValue) =>
            overrides != null && overrides.TryGetValue(slotId, out var v) ? v.AsNumber() : baseValue;
        public Vector GetVector(string slotId, Vector baseValue) =>
            overrides != null && overrides.TryGetValue(slotId, out var v) ? v.AsVector() : baseValue;
        public bool GetBool(string slotId, bool baseValue) =>
            overrides != null && overrides.TryGetValue(slotId, out var v) ? v.AsBool() : baseValue;
        public Color GetColor(string slotId, Color baseValue) =>
            overrides != null && overrides.TryGetValue(slotId, out var v) ? v.AsColor() : baseValue;
        public string GetString(string slotId, string baseValue) =>
            overrides != null && overrides.TryGetValue(slotId, out var v) ? v.AsString() : baseValue;
        public DriverValue GetResource(string slotId, DriverValue baseValue) =>
            overrides != null && overrides.TryGetValue(slotId, out var v) ? v : baseValue;
    }

    static PluginRegistry CreateRegistry() {
        var loader = new PluginLoader();
        loader.Load(new PrefabPlugin());
        loader.Load(new MissingContentPlugin());
        loader.Load(new Desuwa.CorePlugin.CorePlugin(TimeProvider.System));
        loader.Load(new GenTestPlugin());
        return loader.Registry;
    }

    [Fact]
    public void ZeroFieldCalls_RegistersInheritedAndDerivedFieldsAndSlots() {
        var registry = CreateRegistry();
        var reg = registry[typeof(GenDerivedModel)];
        var fields = reg.GetFields();

        Assert.Equal("baseOpacity", fields[0].Id);
        Assert.Equal(GenBaseModel.BaseOpacityField.Id, fields[0].Id);
        Assert.Contains(fields, f => f.Id == "angle");
        Assert.Contains(fields, f => f.Id == "scale");
        Assert.Contains(fields, f => f.Id == "offset");
        Assert.Contains(fields, f => f.Id == "tint");
        Assert.Contains(fields, f => f.Id == "mode");
        Assert.Contains(fields, f => f.Id == "title");
        Assert.Contains(fields, f => f.Id == "notes");
        Assert.Contains(fields, f => f.Id == "count");
        Assert.Contains(fields, f => f.Id == "detail");
        Assert.Contains(fields, f => f.Id == "betaOnly");
        Assert.Contains(fields, f => f.Id == "gammaOnly");
        Assert.Contains(fields, f => f.Id == "optionalSize");
        Assert.Contains(fields, f => f.Id == "optionalNote");

        // Auto single + multi inspectors registered without calling .Inspector(...)
        Assert.NotNull(reg.GetInspector(multi: false));
        Assert.NotNull(reg.GetInspector(multi: true));

        // Drivable slots registered automatically (including custom AngleSlot)
        var slots = reg.GetDriverSlots();
        Assert.Contains(slots, s => s.Id == "baseOpacity");
        var angleSlot = Assert.Single(slots, s => s.Id == "angle");
        Assert.Equal("°", angleSlot.Unit);
        Assert.False(angleSlot.Clamp);
    }

    [Fact]
    public void AdvancedGrouping_PreservesVisibilityAndExplicitEditorSelection() {
        var registry = CreateRegistry();
        var caption = Assert.Single(registry[typeof(GenTestElement)].GetFields());
        Assert.True(caption.IsAdvanced);
        Assert.False(caption.ShowInInspector);
        Assert.NotNull(caption.Type.Hints.EditorKey);

        var detail = Assert.Single(registry[typeof(GenDerivedModel)].GetFields(), f => f.Id == "detail");
        Assert.True(detail.IsAdvanced);
        Assert.True(detail.ShowInInspector);
        var model = new GenDerivedModel();
        using var binding = detail.CreateModelBinding(model);
        Assert.False(binding.IsVisible);
        Assert.True(detail.ShouldPersist(model));
        model.Mode = SampleGenMode.Beta;
        Assert.True(binding.IsVisible);
    }

    [Fact]
    public void AdvancedDeclaration_DoesNotMutateSharedFieldOrLoseAccessors() {
        var field = GenDerivedModel.AngleField.Advanced();
        Assert.False(GenDerivedModel.AngleField.IsAdvanced);
        Assert.True(field.IsAdvanced);
        Assert.Same(GenDerivedModel.AngleField.Slot, field.Slot);
        var model = new GenDerivedModel();
        field.Write(model, 45);
        Assert.Equal(45, model.Angle);
    }

    [Fact]
    public void TypeDerivations_Defaults_AndPredicatesMatchAttributes() {
        var model = new GenDerivedModel();
        Assert.Equal(0.8, model.BaseOpacity);
        Assert.Equal(1.5, model.Scale);
        Assert.Equal(new Vector(0.5, 0.25), model.Offset);
        Assert.Equal(Color.FromArgb(255, 10, 20, 30), model.Tint);
        Assert.Equal(SampleGenMode.Alpha, model.Mode);
        Assert.Equal("Hello", model.Title);
        Assert.Equal(3, model.Count);
        Assert.Null(model.OptionalSize);
        Assert.Null(model.OptionalNote);

        Assert.Equal("×", GenDerivedModel.ScaleField.Hints.Number?.Unit);
        Assert.True(GenDerivedModel.NotesField.Hints.Text?.Multiline);
        Assert.Equal("Enter title", GenDerivedModel.TitleField.Hints.Text?.Placeholder);
        Assert.False(GenDerivedModel.TitleField.Accepts("   "));
        Assert.True(GenDerivedModel.OptionalSizeField.Hints.IsOptional);
        Assert.True(GenDerivedModel.OptionalNoteField.Hints.IsOptional);
        Assert.False(GenDerivedModel.CountField.Accepts(11));
        Assert.True(GenDerivedModel.AngleField.Accepts(720));

        // Predicates: instance property, instance method, static method
        Assert.False(GenDerivedModel.DetailField.Visible!(model));
        Assert.False(GenDerivedModel.BetaOnlyField.Active!(model));
        Assert.False(GenDerivedModel.GammaOnlyField.ShouldPersist(model));

        model.Mode = SampleGenMode.Beta;
        Assert.True(GenDerivedModel.DetailField.Visible!(model));
        Assert.True(GenDerivedModel.BetaOnlyField.Active!(model));
        Assert.False(GenDerivedModel.GammaOnlyField.ShouldPersist(model));

        model.Mode = SampleGenMode.Gamma;
        Assert.True(GenDerivedModel.DetailField.Visible!(model));
        Assert.False(GenDerivedModel.BetaOnlyField.Active!(model));
        Assert.True(GenDerivedModel.GammaOnlyField.ShouldPersist(model));
        Assert.True(GenDerivedModel.GammaOnlyField.Visible!(model));
        Assert.True(GenDerivedModel.GammaOnlyField.Active!(model));
    }

    [Fact]
    public void PartialHooks_ObservableNotifications_AndUndoRedoWork() {
        var registry = CreateRegistry();
        var element = new GenTestElement();
        var mod = new GenDerivedModel();
        element.Modifiers.Add(mod);
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(element));
        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        var history = session.History;

        int changing = 0, changed = 0;
        mod.PropertyChanging += (_, e) => { if (e.PropertyName == nameof(GenDerivedModel.Angle)) changing++; };
        mod.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(GenDerivedModel.Angle)) changed++; };

        mod.Angle = 45;
        mod.BaseOpacity = 0.5;
        history.Checkpoint([element]);

        Assert.Equal(1, changing);
        Assert.Equal(1, changed);
        Assert.Equal(45, mod.LastAngleChanging);
        Assert.Equal(1, mod.AngleChangedCount);
        Assert.Equal(1, mod.BaseChangeCount);
        Assert.True(history.CanUndo);

        history.Replay(redo: false);
        Assert.Equal(0, mod.Angle);
        Assert.Equal(0.8, mod.BaseOpacity);

        history.Replay(redo: true);
        Assert.Equal(45, mod.Angle);
        Assert.Equal(0.5, mod.BaseOpacity);
    }

    [Fact]
    public void JsonRoundtrip_RespectsWhenPredicateAndOptionalFields() {
        var registry = CreateRegistry();
        var serializer = new SceneSerializer(registry);

        var element = new GenTestElement { Caption = "updated" };
        var mod = new GenDerivedModel {
            BaseOpacity = 0.4,
            Angle = 90,
            Scale = 2.25,
            Offset = new(1, 2),
            Mode = SampleGenMode.Gamma,
            GammaOnly = true,
            OptionalSize = 42,
            OptionalNote = "hi"
        };
        element.Modifiers.Add(mod);
        var doc = TestRegistry.CreateDocument(registry, container => container.Children.Add(element));

        var roundtrip = serializer.Deserialize(serializer.Serialize(doc));
        var rtRoot = Assert.IsType<GenTestElement>(Assert.Single(((IContainer)roundtrip.Root).Children));
        Assert.Equal("updated", rtRoot.Caption);
        var rtMod = Assert.IsType<GenDerivedModel>(Assert.Single(rtRoot.Modifiers));
        Assert.Equal(0.4, rtMod.BaseOpacity);
        Assert.Equal(90, rtMod.Angle);
        Assert.Equal(2.25, rtMod.Scale);
        Assert.Equal(new Vector(1, 2), rtMod.Offset);
        Assert.Equal(SampleGenMode.Gamma, rtMod.Mode);
        Assert.True(rtMod.GammaOnly);
        Assert.Equal(42, rtMod.OptionalSize);
        Assert.Equal("hi", rtMod.OptionalNote);

        // When Mode is Alpha, gammaOnly must not be persisted
        rtMod.Mode = SampleGenMode.Alpha;
        var json = Encoding.UTF8.GetString(serializer.Serialize(roundtrip));
        Assert.DoesNotContain("\"gammaOnly\"", json);
    }

    [Fact]
    public void SingleArgDriverValuesGet_ReadsAttachedModelBaseOrDrivenValue() {
        var mod = new GenDerivedModel { Angle = 15, BaseOpacity = 0.6 };

        var undriven = new FakeDriverValues(mod);
        Assert.Equal(15, undriven.Get(GenDerivedModel.AngleField));
        Assert.Equal(0.6, undriven.Get(GenBaseModel.BaseOpacityField));

        var driven = new FakeDriverValues(mod, new Dictionary<string, DriverValue> {
            ["angle"] = DriverValue.FromNumber(120),
            ["baseOpacity"] = DriverValue.FromNumber(0.25)
        });
        Assert.Equal(120, driven.Get(GenDerivedModel.AngleField));
        Assert.Equal(0.25, driven.Get(GenBaseModel.BaseOpacityField));
    }

    [Fact]
    public void CorePluginMigratedModels_PreserveSchemaAndPredicates() {
        var registry = TestRegistry.CreateCore();

        var opacity = registry[typeof(OpacityModifier)];
        Assert.Single(opacity.GetFields(), f => f.Id == "opacity" && f.Drivable);
        Assert.Single(opacity.GetDriverSlots(), s => s.Id == "opacity");

        var rotate = registry[typeof(RotateModifier)];
        Assert.Equal(["angle", "speedDegPerSec"], rotate.GetFields().Select(f => f.Id));

        var pattern = new PatternElement { Kind = PatternKind.Dots };
        Assert.False(PatternElement.MotifAngleField.Visible!(pattern));
        pattern.Kind = PatternKind.Grid;
        Assert.True(PatternElement.MotifAngleField.Visible!(pattern));

        var nowPlaying = new NowPlayingElement { Layout = NowPlayingLayout.Compact, ShowCover = true };
        Assert.False(NowPlayingElement.ShowAlbumField.Visible!(nowPlaying));
        Assert.True(NowPlayingElement.CoverCornerRadiusField.Visible!(nowPlaying));
        nowPlaying.Layout = NowPlayingLayout.Vinyl;
        Assert.True(NowPlayingElement.ShowAlbumField.Visible!(nowPlaying));
        Assert.False(NowPlayingElement.CoverCornerRadiusField.Visible!(nowPlaying));

        var calendar = new CalendarElement { Layout = CalendarLayout.WeekStrip };
        Assert.False(CalendarElement.ShowAdjacentMonthDaysField.Visible!(calendar));
        Assert.False(CalendarElement.TimeZoneIdField.Accepts("No/SuchZone"));

        var clock = registry[typeof(ClockElement)];
        Assert.Equal(["format", "timeZoneId"], clock.GetFields().Select(f => f.Id));
        Assert.False(ClockElement.TimeZoneIdField.Accepts("Bad/Zone"));

        // Verify dogfooded MediaTransition ([Model] + [ModelProperty]) and MediaElement ([Owned])
        var transition = registry[typeof(MediaTransition)];
        Assert.Equal(["kind", "duration", "easing", "direction", "scale"], transition.GetFields().Select(f => f.Id));
        var media = new MediaElement();
        Assert.Same(media, media.Transition.Owner);

        // Verify dogfooded ResourceSequenceDriver ([Driver] + [ModelProperty])
        var seq = registry[typeof(ResourceSequenceDriver)];
        Assert.Equal(["interval", "shuffle"], seq.GetFields().Select(f => f.Id));
    }

    [Fact]
    public void OwnedAndOwnedCollectionAttributes_AttachOwnershipAndRoundtripJson() {
        var registry = CreateRegistry();
        var reg = Assert.IsType<ElementRegistration>(registry[typeof(GenOwnedElement)]);
        Assert.NotNull(reg.Catalog);
        Assert.Equal("测试组件", reg.Catalog!.Name);
        Assert.Equal("测试", reg.Catalog.Category);
        Assert.NotNull(reg.Catalog.IconFactory);

        var elem = new GenOwnedElement();
        elem.Primary.Value = 42;
        elem.Secondary.Value = new GenChildModel { Value = 77 };
        elem.Items.Items = [new GenChildModel { Value = 1 }, new GenChildModel { Value = 2 }];

        Assert.Same(elem, elem.Primary.Owner);
        Assert.Same(elem, elem.Secondary.Value!.Owner);
        Assert.All(elem.Items.Items, item => Assert.Same(elem, item.Owner));

        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(elem));
        var serializer = new SceneSerializer(registry);
        var rt = serializer.Deserialize(serializer.Serialize(doc));
        var rtElem = Assert.IsType<GenOwnedElement>(Assert.Single(((IContainer)rt.Root).Children));

        Assert.Equal(42, rtElem.Primary.Value);
        Assert.Same(rtElem, rtElem.Primary.Owner);
        Assert.NotNull(rtElem.Secondary.Value);
        Assert.Equal(77, rtElem.Secondary.Value!.Value);
        Assert.Equal([1.0, 2.0], rtElem.Items.Items.Select(i => i.Value));
    }

    [Fact]
    public void Stage15ErgonomicFeatures_WorkEndToEnd() {
        var registry = CreateRegistry();

        // 1. Generic ModelNode + DriverSlot amount hints + UseSlotUnits + int DragStep + EnabledDefault
        var genDriverReg = Assert.IsType<DriverRegistration>(registry[typeof(GenGenericDriver<double>)]);
        Assert.Equal(["amount", "alwaysUnits", "delayMs", "optWidth", "tag"], genDriverReg.GetFields().Select(f => f.Id));

        var amountSlot = Assert.Single(genDriverReg.GetDriverSlots());
        Assert.Equal(-50, amountSlot.MinAmount);
        Assert.Equal(50, amountSlot.MaxAmount);
        Assert.Equal(5, amountSlot.DefaultAmount);

        var drv = new GenGenericDriver<double> { Amount = 2 };
        Assert.True(GenGenericDriver<double>.AmountField.UseSlotUnits!(drv));
        drv.Amount = -1;
        Assert.False(GenGenericDriver<double>.AmountField.UseSlotUnits!(drv));
        Assert.True(GenGenericDriver<double>.AlwaysUnitsField.UseSlotUnits!(drv));

        Assert.Equal(2.5, GenGenericDriver<double>.DelayMsField.Hints.Number!.DragStep);
        Assert.Equal(128.0, GenGenericDriver<double>.OptWidthField.Hints.EnabledDefault);

        // 2. 2-arg OnChanging/OnChanged + NotifyAlso
        var notified = new List<string?>();
        drv.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        drv.Tag = "next";
        Assert.Equal(("init", "next"), drv.LastTagChanging);
        Assert.Equal(("init", "next"), drv.LastTagChanged);
        Assert.Contains(nameof(GenGenericDriver<double>.Tag), notified);
        Assert.Contains(nameof(GenGenericDriver<double>.TagDisplay), notified);

        // 3. [Arrangement] + builder.Arrangement<T>()
        var arrReg = Assert.IsType<ArrangementRegistration>(registry[typeof(GenTestArrangement)]);
        Assert.Equal("test.gen:gen-arr", arrReg.Id);
        Assert.Equal("测试布局", arrReg.ArrangementName);
        Assert.Equal(["spacing"], arrReg.GetFields().Select(f => f.Id));

        // 4. [Display(Name = ...)] on enum values
        var choices = GenDerivedModel.ModeField.Choices;
        Assert.Equal("阿尔法", choices[0].Label);
        Assert.Equal("贝塔", choices[1].Label);
        Assert.Equal("Gamma", choices[2].Label);

        // 5. Registration-side builder.Editor(field, ...) attaches EditorKey without polluting model
        var elemReg = registry[typeof(GenTestElement)];
        var regCaptionField = Assert.Single(elemReg.GetFields());
        Assert.NotNull(regCaptionField.Type.Hints.EditorKey);
        Assert.Null(GenTestElement.CaptionField.Type.Hints.EditorKey);
    }
}
