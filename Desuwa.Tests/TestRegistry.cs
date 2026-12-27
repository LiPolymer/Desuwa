using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

internal static class TestRegistry {
    public static PluginRegistry CreateCore() {
        var loader = new PluginLoader();
        loader.Load(new PrefabPlugin());
        loader.Load(new MissingContentPlugin());
        loader.Load(new Desuwa.CorePlugin.CorePlugin(TimeProvider.System));
        return loader.Registry;
    }

    public static FileSlotType CreateImageSlot() => new(
        "image",
        new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg"] },
        static path => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase),
        static (_, _) => Task.CompletedTask);

    public static SceneDocument CreateDocument(PluginRegistry registry, Action<IContainer>? configure = null) {
        var root = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        root.Name = "Root";
        configure?.Invoke(root);
        return new SceneDocument(root);
    }

    public static ModelField<T> FindField<T>(PluginRegistry registry, Type modelType, string fieldId) {
        var fields = registry[modelType].GetFields();
        var field = fields.FirstOrDefault(f => f.Id == fieldId);
        Assert.NotNull(field);
        return Assert.IsType<ModelField<T>>(field);
    }

    public sealed class TestEditSession(SceneHistory history, Func<IReadOnlyList<Element>> getSelection) : IPropertyEditSession {
        public IDisposable BeginEdit(string? description = null) => history.BeginTransaction(getSelection);
    }

    public sealed class FakeModel : OwnedModel {
        double _opacity = 1.0;
        string _label = "default";

        public double Opacity {
            get => _opacity;
            set => SetProperty(ref _opacity, value);
        }

        public string Label {
            get => _label;
            set => SetProperty(ref _label, value);
        }
    }

    public sealed class FakePlugin : IPlugin {
        public string Id => "desuwa.tests.fake";
        public static readonly ModelField<double> OpacityField = new("opacity", "不透明度", Properties.Ratio, 1.0, drivable: true);

        public void Register(PluginBuilder builder) {
            builder.Model<FakeModel>("fake-model")
                .Field(OpacityField, m => m.Opacity, (m, v) => m.Opacity = v);
        }
    }
}
