using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class ServiceLifetimeTests : IDisposable {
    readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desuwa-scopes-");
    readonly List<string> _released = [];
    readonly PluginRegistry _registry;
    readonly Borrowed _borrowed = new();

    public ServiceLifetimeTests() {
        var loader = new PluginLoader(_root.FullName);
        loader.Load(new DesuwaFrameworkPlugin());
        loader.Load(Activator.CreateInstance<Desuwa.CorePlugin.CorePlugin>());
        loader.Load(new Services(_released, _borrowed));
        _registry = loader.Registry;
    }

    public void Dispose() => _root.Delete(true);

    sealed class Borrowed : IDisposable {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    sealed class AppResource(List<string> order) : IDisposable {
        public void Dispose() => order.Add("application");
    }

    sealed class WorkspaceResource(AppResource app, List<string> order) : IDisposable {
        public AppResource Application { get; } = app;
        public void Dispose() => order.Add("workspace");
    }

    sealed class SceneResource(WorkspaceResource workspace, List<string> order) : IDisposable {
        public WorkspaceResource Workspace { get; } = workspace;
        public void Dispose() => order.Add("scene");
    }

    sealed class FailingResource : IDisposable {
        public void Dispose() => throw new InvalidOperationException("dispose failure");
    }

    sealed class Services(List<string> order, Borrowed borrowed) : IPlugin {
        public string Id => "test.lifetimes";
        public void Register(PluginBuilder builder) {
            builder.ServiceInstance(borrowed);
            builder.Service(ServiceScope.Application, () => new AppResource(order));
            builder.Service(ServiceScope.Workspace, sp => new WorkspaceResource(sp.Require<AppResource>(), order));
            builder.Service(sp => new SceneResource(sp.Require<WorkspaceResource>(), order));
            builder.Service(() => new FailingResource());
        }
    }

    [Fact]
    public void MissingParentsNeverCreateBroaderServicesOrCaptureNarrowerOnes() {
        using var scene = _registry.CreateServiceScope(ServiceScope.Scene);
        using var app = _registry.CreateServiceScope(ServiceScope.Application);
        using var skipped = _registry.CreateServiceScope(ServiceScope.Scene, app);
        Assert.Null(scene.Get<AppResource>());
        Assert.Null(scene.Get<WorkspaceResource>());
        Assert.Null(app.Get<SceneResource>());
        Assert.Null(app.Get<WorkspaceResource>());
        Assert.Null(skipped.Get<WorkspaceResource>());
        Assert.Same(app.Require<AppResource>(), skipped.Require<AppResource>());
        Assert.Throws<InvalidOperationException>(() => skipped.Require<SceneResource>());
    }

    [Fact]
    public void StandalonePreviewOwnsItsChainEvenWhenAuthorProvidesHostServices() {
        using var author = SceneSession.CreateIsolated(TestRegistry.CreateDocument(_registry), _registry);
        var live = author.Services.Require<SceneResource>();
        using var preview = SceneSession.CreateIsolated(TestRegistry.CreateDocument(_registry), _registry,
            ScenePurpose.Preview, author.Services);
        var copy = preview.Services.Require<SceneResource>();
        Assert.NotSame(live.Workspace, copy.Workspace);
        Assert.NotSame(live.Workspace.Application, copy.Workspace.Application);
        Assert.Same(_borrowed, preview.Services.Require<Borrowed>());
        preview.Services.Require<FailingResource>();
        Assert.Throws<InvalidOperationException>(preview.Dispose);
        preview.Dispose();
        Assert.Equal(["scene", "workspace", "application"], _released);
        Assert.False(_borrowed.Disposed);
        Assert.Same(live, author.Services.Require<SceneResource>());
        Assert.Throws<ObjectDisposedException>(() => preview.Services.Get<AppResource>());
    }

    [Fact]
    public void DesktopSharesWorkspaceUntilLastSceneWhilePrefabBorrowsOnlyApplication() {
        var library = new SceneLibrary(_root.FullName, _registry);
        using var overrides = library.Overrides;
        var assets = new AssetServices(new AssetLibrary(_root.FullName, _registry), _registry);
        using var app = _registry.CreateServiceScope(ServiceScope.Application, assets);
        using var pool = new SceneRuntimePool(library, app, _ => { }, () => { });
        var a = library.Add("A", TestRegistry.CreateDocument(_registry));
        var b = library.Add("B", TestRegistry.CreateDocument(_registry));
        var first = pool.Acquire(a.Id, out _)!.Session;
        var second = pool.Acquire(b.Id, out _)!.Session;
        var one = first.Services.Require<SceneResource>();
        var two = second.Services.Require<SceneResource>();
        Assert.NotSame(one, two);
        Assert.Same(one.Workspace, two.Workspace);
        var scoped = first.Services.Require<ScopedAssetServices>();
        using (var editor = scoped.CreateEditorSession(TestRegistry.CreateDocument(_registry))) {
            var draft = editor.Services.Require<SceneResource>();
            Assert.Same(scoped, editor.Services.Require<IFileResolver>());
            Assert.NotSame(one.Workspace, draft.Workspace);
            Assert.Same(one.Workspace.Application, draft.Workspace.Application);
        }
        Assert.Equal(["scene", "workspace"], _released);
        pool.ReleaseIfUnused(a.Id);
        Assert.Equal(["scene", "workspace", "scene"], _released);
        pool.ReleaseIfUnused(b.Id);
        Assert.Equal(["scene", "workspace", "scene", "scene", "workspace"], _released);
        var reopened = pool.Acquire(a.Id, out _)!.Session.Services.Require<WorkspaceResource>();
        Assert.NotSame(one.Workspace, reopened);
        Assert.Same(one.Workspace.Application, reopened.Application);
    }
}
