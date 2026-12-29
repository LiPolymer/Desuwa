using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Desuwa.Mcp;

internal sealed class Tools(Workspace workspace) {
    readonly SemaphoreSlim _gate = new(1);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 256 };

    internal void Register(McpServerOptions options) {
        void Add(string name, string description, Delegate handler) =>
            options.ToolCollection!.Add(McpServerTool.Create(handler, new() { Name = name, Description = description }));

        Add("catalog.search", "Discover registered element, modifier, arrangement, driver and owned model type IDs plus prefab IDs.",
            (string query = "") => Read(() => Catalog.Search(workspace.Registry, query)));
        Add("catalog.describe", "Get encoded defaults, bounds, choices, driver slots and placement fields for a registered type ID.",
            (string type) => Read(() => Catalog.Describe(workspace.Registry[type])));
        Add("assets.list", "List workspace managed file references and candidate media files in inbox/.",
            () => Read(workspace.ListAssets));
        Add("assets.import", "Import one media file by leaf name from workspace/inbox. Returns the encoded managed reference.",
            (string file, CancellationToken token) => Run(() => workspace.Import(file, token), token));
        Add("scene.open", "Replace the draft from a saved name or a template: Blank, GradientClock, FluidDashboard, TidalLight. Discards unsaved changes only if discard=true.",
            (string? name = null, string template = "Blank", bool discard = false) => Read(() => workspace.Open(name, template, discard)));
        Add("scene.inspect", "Read the current revision and native scene JSON with stable IDs. Use catalog.describe for values omitted from state.",
            () => Read(workspace.Inspect));
        Add("scene.patch", """
            Atomic ordered batch on a private draft. revision must match scene.inspect. Use GUIDs, root, or $aliases declared earlier in this batch.
            Operations with example keys (omit unused keys):
            createElement(parent,type,name,as,fields), addModifier(target,type,as,fields), setField(target,field,value),
            setOwned(target,field,value), setPlacement(target,fields), setArrangement(target,type,as,fields), setEnabled(target,value), rename(target,name), move(target,index), remove(target),
            createVariable(name,kind,value,as), setVariable(target,value), setDriverStack(target,field,drivers),
            expose(target,field,name,group), unexpose(id), instantiatePrefab(target,id,as).
            Use target paths like $bg/brush for fixed owned fields. setOwned accepts native child records. fields is an object of native encoded values. Driver list items: {type,fields?,stacks?} or {variable:"$ref"}.
            For variable targets drive "value". Example [{"op":"createElement","parent":"root","type":"desuwa.core:clock","as":"$c","fields":{"format":"HH:mm"}}].
            """, (long revision, JsonObject[] operations) => Read(() => workspace.Patch(revision, operations)));
        Add("scene.validate", "Check schema, references, exposed parameters and modifier compatibility.", () => Read(workspace.Validate));
        Add("scene.undo", "Undo one patch.", (long revision) => Read(() => workspace.Replay(revision, false)));
        Add("scene.redo", "Redo one patch.", (long revision) => Read(() => workspace.Replay(revision, true)));
        Add("scene.render", "Render the draft at the requested DIP size (1:1 pixels), returning PNG plus transformed host bounds. Optional crop [x,y,w,h].",
            (CancellationToken token, int width = 1280, int height = 720, int[]? crop = null) =>
                Run(() => workspace.Render(width, height, true, crop, token), token));
        Add("scene.measure", "Measure element host bounding boxes relative to the scene, in DIP.",
            (CancellationToken token, int width = 1280, int height = 720) =>
                Run(() => workspace.Render(width, height, false, null, token), token));
        Add("scene.save", "Write a named .json draft in the workspace. Existing names require overwrite=true.",
            (long revision, string name, bool overwrite = false) => Read(() => workspace.Save(revision, name, overwrite)));
        Add("scene.export", "Export current draft with managed dependencies to <name>.desu.zip. Does not overwrite.",
            (long revision, string name, CancellationToken token) => Run(() => workspace.Export(revision, name, token), token));
    }

    Task<CallToolResult> Read(Func<object> action) => Run(() => Task.FromResult(action()), CancellationToken.None);

    // The SDK may dispatch concurrent requests. Keep each asynchronous render/export on one revision.
    async Task<CallToolResult> Run(Func<Task<object>> action, CancellationToken token) {
        await _gate.WaitAsync(token);
        try {
            var result = await Dispatcher.UIThread.InvokeAsync(action);
            var frame = result as Frame;
            List<ContentBlock> content = [new TextContentBlock { Text = JsonSerializer.Serialize(frame?.Info ?? result, Json) }];
            if (frame?.Png is { } png) content.Add(ImageContentBlock.FromBytes(png, "image/png"));
            return new() { Content = content };
        } catch (Exception ex) when (ex is not OperationCanceledException) {
            return new() { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] };
        } finally {
            _gate.Release();
        }
    }
}
