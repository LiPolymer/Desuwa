using System.Text.Json.Nodes;
using Avalonia.Threading;
using Desuwa.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Desuwa.Mcp;

internal sealed class Tools(Workspace workspace) {
    readonly SemaphoreSlim _gate = new(1);

    internal void Register(McpServerOptions options) {
        void Add(string name, string description, Delegate handler) =>
            options.ToolCollection!.Add(McpServerTool.Create(handler, new() { Name = name, Description = description }));

        Add("catalog_search", "Discover registered element, modifier, arrangement, driver and owned model type IDs plus prefab IDs.",
            (string query = "") => Read(() => Catalog.Search(workspace.Registry, query)));
        Add("catalog_describe", Catalog.DescribeHelp,
            (string? type = null, string[]? types = null, string? detail = null) =>
                Read(() => Catalog.Describe(workspace.Registry, type, types, detail)));
        Add("script_describe", AuthoringScript.DescribeHelp,
            (string? type = null, bool typescript = false, string[]? types = null, string? detail = null) =>
                Read(() => AuthoringScript.Describe(workspace.Registry, type, typescript, types, detail)));
        Add("script_evaluate", AuthoringScript.EvaluateHelp,
            (string code, CancellationToken ct) => Run(() => workspace.ScriptAsync(code, null, ct), ct));
        Add("script_execute", AuthoringScript.ExecuteHelp,
            (long revision, string code, CancellationToken ct) => Run(() => workspace.ScriptAsync(code, revision, ct), ct));
        Add("assets_list", "List workspace managed file references and candidate media files in inbox/.",
            () => Read(workspace.ListAssets));
        Add("assets_import", "Import one media file by leaf name from workspace/inbox. Returns the encoded managed reference.",
            (string file, CancellationToken token) => Run(() => workspace.Import(file, token), token));
        Add("scene_open", "Replace the draft from a saved name or a template: Blank, GradientClock, FluidDashboard, TidalLight. Discards unsaved changes only if discard=true.",
            (string? name = null, string template = "Blank", bool discard = false) => Read(() => workspace.Open(name, template, discard)));
        Add("scene_inspect", "Read the current revision and native scene JSON with stable IDs. Use catalog_describe for values omitted from state.",
            () => Read(workspace.Inspect));
        Add("scene_patch", "Atomic ordered batch on a private draft. revision must match scene_inspect. " + PatchExecutor.Help,
            (long revision, JsonObject[] operations) => Read(() => workspace.Patch(revision, operations)));
        Add("scene_validate", "Check schema, references, exposed parameters and modifier compatibility.", () => Read(workspace.Validate));
        Add("scene_undo", "Undo one patch.", (long revision) => Read(() => workspace.Replay(revision, false)));
        Add("scene_redo", "Redo one patch.", (long revision) => Read(() => workspace.Replay(revision, true)));
        Add("editor_diagnostics", SceneFrame.DiagnosticsHelp + " Uses an isolated preview of the draft.",
            (CancellationToken token, string? target = null, int width = 1280, int height = 720) =>
                Run(() => workspace.Render(width, height, false, null, token, diagnostics: true, target: target), token));
        Add("scene_render", "Render the draft at the requested DIP size (1:1 pixels), returning PNG plus transformed host bounds. Optional crop [x,y,w,h].",
            (CancellationToken token, int width = 1280, int height = 720, int[]? crop = null) =>
                Run(() => workspace.Render(width, height, true, crop, token), token));
        Add("scene_measure", "Measure element host bounding boxes relative to the scene, in DIP.",
            (CancellationToken token, int width = 1280, int height = 720) =>
                Run(() => workspace.Render(width, height, false, null, token), token));
        Add("scene_save", "Write a named .json draft in the workspace. Existing names require overwrite=true.",
            (long revision, string name, bool overwrite = false) => Read(() => workspace.Save(revision, name, overwrite)));
        Add("scene_export", "Export current draft with managed dependencies to <name>.desu.zip. Does not overwrite.",
            (long revision, string name, CancellationToken token) => Run(() => workspace.Export(revision, name, token), token));
    }

    Task<CallToolResult> Read(Func<object> action) => Run(() => Task.FromResult(action()), CancellationToken.None);

    // The SDK may dispatch concurrent requests. Keep each asynchronous render/export on one revision.
    async Task<CallToolResult> Run(Func<Task<object>> action, CancellationToken token) {
        await _gate.WaitAsync(token);
        try {
            var result = await Dispatcher.UIThread.InvokeAsync(action);
            var frame = result as Frame;
            return AuthoringResponse.Create(frame?.Info ?? result, frame?.Png);
        } catch (Exception ex) when (ex is not OperationCanceledException) {
            return new() { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] };
        } finally {
            _gate.Release();
        }
    }
}
