using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class AuditContentModelTests {
    sealed class ThrowingModel : OwnedModel {
        public double Value { get; set; }
        public bool ThrowOnWrite { get; set; }
    }

    sealed class ThrowingPlugin : IPlugin {
        public string Id => "desuwa.tests.audit";
        public static readonly ModelField<double> ValueField = new("value", "Value", Properties.Number, 0);

        public void Register(PluginBuilder builder) {
            builder.Model<ThrowingModel>("throwing-model")
                .Field(ValueField, m => m.Value, (m, v) => {
                    if (m.ThrowOnWrite) throw new InvalidOperationException("rollback failed");
                    m.Value = v;
                });
        }
    }

    sealed class TrackingEditSession : IPropertyEditSession {
        public int BeginCount { get; private set; }
        public int DisposeCount { get; private set; }

        public IDisposable BeginEdit(string? description = null) {
            BeginCount++;
            return new Token(() => DisposeCount++);
        }

        sealed class Token(Action onDispose) : IDisposable {
            bool _disposed;
            public void Dispose() {
                if (_disposed) return;
                _disposed = true;
                onDispose();
            }
        }
    }

    [Fact]
    public void ModelBinding_CancelEdit_DisposesEditSessionEvenWhenRollbackThrows() {
        var loader = new PluginLoader();
        loader.Load(new ThrowingPlugin());
        var field = TestRegistry.FindField<double>(loader.Registry, typeof(ThrowingModel), "value");
        var model = new ThrowingModel { Value = 1 };
        var session = new TrackingEditSession();
        using var binding = new ModelBinding<double>(model, field, session);

        binding.BeginEdit();
        binding.Set(2);
        model.ThrowOnWrite = true;

        Assert.Throws<InvalidOperationException>(binding.CancelEdit);
        Assert.Equal(1, session.BeginCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public void OverrideBinding_CancelEdit_DisposesEditSessionEvenWhenRollbackThrows() {
        var field = new ModelField<double>("value", "Value", Properties.Number, 0);
        var session = new TrackingEditSession();
        bool hasOverride = false;
        double current = 0;
        bool throwOnWrite = false;
        bool throwOnClear = false;

        using var binding = new OverrideBinding<double>(
            field,
            defaultValue: 0,
            read: () => (hasOverride, current),
            write: v => {
                if (throwOnWrite) throw new InvalidOperationException("write failed");
                hasOverride = true;
                current = v;
            },
            clear: () => {
                if (throwOnClear) throw new InvalidOperationException("clear failed");
                hasOverride = false;
                current = 0;
            },
            editSession: session);

        // Case 1: rollback calls clear() and throws.
        binding.BeginEdit();
        binding.Set(5);
        throwOnClear = true;
        Assert.Throws<InvalidOperationException>(binding.CancelEdit);
        Assert.Equal(1, session.BeginCount);
        Assert.Equal(1, session.DisposeCount);

        // Case 2: rollback calls write() and throws.
        throwOnClear = false;
        binding.BeginEdit();
        binding.Set(9);
        throwOnWrite = true;
        Assert.Throws<InvalidOperationException>(binding.CancelEdit);
        Assert.Equal(2, session.BeginCount);
        Assert.Equal(2, session.DisposeCount);
    }

    [Fact]
    public void CloneContext_RemapReferences_HandlesSwapAndChainOverrideKeys() {
        var registry = TestRegistry.CreateCore();
        var prefab = new PrefabElement { PrefabId = Guid.NewGuid() };
        var idA = Guid.NewGuid();
        var idB = Guid.NewGuid();
        var idC = Guid.NewGuid();
        var valA = DriverValue.FromNumber(1);
        var valB = DriverValue.FromNumber(2);
        var valC = DriverValue.FromNumber(3);

        prefab.SetOverride(idA, valA);
        prefab.SetOverride(idB, valB);
        prefab.SetOverride(idC, valC);

        // Swap A <-> B and preserve C.
        var swap = new Dictionary<Guid, Guid> { [idA] = idB, [idB] = idA };
        var swapped = new CloneContext(registry) {
            ExternalIdRemap = id => swap.TryGetValue(id, out var next) ? next : null
        }.Clone(prefab);

        Assert.Equal(valB, swapped.Overrides[idA]);
        Assert.Equal(valA, swapped.Overrides[idB]);
        Assert.Equal(valC, swapped.Overrides[idC]);

        // Chain A -> B -> C -> D.
        var idD = Guid.NewGuid();
        var chain = new Dictionary<Guid, Guid> { [idA] = idB, [idB] = idC, [idC] = idD };
        var chained = new CloneContext(registry) {
            ExternalIdRemap = id => chain.TryGetValue(id, out var next) ? next : null
        }.Clone(prefab);

        Assert.False(chained.Overrides.ContainsKey(idA));
        Assert.Equal(valA, chained.Overrides[idB]);
        Assert.Equal(valB, chained.Overrides[idC]);
        Assert.Equal(valC, chained.Overrides[idD]);
    }

    [Fact]
    public void CloneContext_RemapReferences_RejectsManyToOneOverrideKeyCollision() {
        var registry = TestRegistry.CreateCore();
        var prefab = new PrefabElement { PrefabId = Guid.NewGuid() };
        var idA = Guid.NewGuid();
        var idB = Guid.NewGuid();
        var target = Guid.NewGuid();

        prefab.SetOverride(idA, DriverValue.FromNumber(1));
        prefab.SetOverride(idB, DriverValue.FromNumber(2));

        var ctx = new CloneContext(registry) {
            ExternalIdRemap = id => id == idA || id == idB ? target : null
        };

        Assert.Throws<ArgumentException>(() => ctx.Clone(prefab));
    }
}
