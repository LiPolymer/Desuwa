using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Desuwa.Editor;

internal sealed class EditorCollaboration : IDisposable {
    readonly SceneSession _session;
    readonly EditorWorkspace _workspace;
    readonly EditorToolWindow _tools;
    readonly List<(Canvas Overlay, Border Marker)> _markers = [];
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _expiry = new();
    CancellationTokenSource? _listener;
    LiveScene? _scene;
    string? _peer, _code;
    bool _ready, _write, _paused;
    internal IPointer? PressedPointer { private get; set; }

    static bool EditingText(Window window) =>
        window.IsActive && window.FocusManager?.GetFocusedElement() is TextBox { IsFocused: true } ||
        window.OwnedWindows.Any(EditingText);

    internal EditorCollaboration(SceneSession session, EditorWorkspace workspace, EditorToolWindow tools) {
        _session = session;
        _workspace = workspace;
        _tools = tools;
        _timer.Tick += (_, _) => ClearMarkers();
        _expiry.Tick += (_, _) => Revoke("配对或授权超时，请重新连接。");
        tools.CollaborationButton.IsVisible = true;
        tools.PeerEndpoint.Text = EditorHttp.Endpoint;
        tools.ListenButton.Click += (_, _) => Listen();
        tools.ReadButton.Click += (_, _) => Approve(false);
        tools.WriteButton.Click += (_, _) => Approve(true);
        tools.DisconnectButton.Click += (_, _) => Stop();
        tools.PauseButton.Click += (_, _) => {
            _paused = !_paused;
            ClearMarkers();
            Update();
        };
        Update();
    }

    void Update() {
        bool active = _scene != null;
        _tools.ListenButton.IsVisible = _listener == null;
        _tools.PeerEndpoint.IsVisible = _ready;
        _tools.DisconnectButton.IsVisible = _listener != null;
        _tools.PermissionButtons.IsVisible = _code != null && !active;
        _tools.PauseButton.IsVisible = active;
        _tools.PauseButton.Content = _paused ? "继续协作" : "暂停协作";
        UpdateTip();
        bool emphasize = _code != null && !_paused;
        _tools.CollaborationButton.Classes.Set("tool", !emphasize);
        _tools.CollaborationButton.Classes.Set("accent", emphasize);
        _tools.PeerStatus.Text = _paused ? "已暂停，助手无法读取或修改场景。" : active ?
            $"助手 {_code} · {(_write ? "可编辑，共用撤销历史" : "只读")}。关闭编辑器时断开。" :
            _code != null ? $"请与助手核对配对码 {_code}。只读也能查看场景数据、路径和画布截图。仅授权信任的助手。" :
            _ready ? "复制下方地址到 MCP 客户端，选择 Streamable HTTP，让助手调用 editor_attach。" :
            _listener != null ? "正在启动本机服务…" : "默认关闭。允许请求后，仍需在这里核对配对码并授权。";
    }

    async void Listen() {
        if (_listener != null) return;
        using var listener = new CancellationTokenSource();
        _listener = listener;
        _tools.PeerActivity.Text = null;
        Update();
        var token = listener.Token;
        void Started() => Dispatcher.UIThread.Post(() => {
            if (_listener != listener) return;
            _ready = true;
            Update();
        });
        void Disconnected(string id) => Dispatcher.UIThread.Post(() => {
            if (_listener == listener && _peer == id) Revoke("助手已断开。");
        });
        try {
            await Task.Run(() => EditorHttp.Serve(CreateTools(token), Started, Disconnected, token), token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
        } catch (Exception e) {
            if (_listener == listener) Stop(e is IOException ? $"无法监听 {EditorHttp.Endpoint}，请检查端口是否被占用。" : e.Message);
        }
    }

    void Renew() {
        _expiry.Stop();
        _expiry.Interval = TimeSpan.FromMinutes(_scene == null ? 2 : 30);
        _expiry.Start();
    }

    object Attach(string id) {
        if (_peer == null) {
            _peer = id;
            _code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            _tools.PeerActivity.Text = null;
            Renew();
            Update();
        }
        if (_scene == null) return new { pending = true, code = _code, next = "Confirm this code with the user in Desuwa, then repeat editor_attach in this session." };
        _scene.Sync();
        return new { permission = _write ? "edit" : "read", _scene.Revision, scene = _session.Document.Id };
    }

    void Approve(bool write) {
        if (_peer == null || _scene != null) return;
        try { _scene = new(_session, _workspace, Guid.NewGuid()); }
        catch (Exception e) { Stop(e.Message); return; }
        _write = write;
        Renew();
        Update();
    }

    bool Busy(LiveScene scene) => scene.Busy || _tools.HierarchyBusy || PressedPointer?.Captured != null || EditingText(_tools);
    object Selection() => _workspace.Selection.Select(e => new { e.Id, e.Name }).ToArray();
    sealed record Frame(object Info, byte[]? Png);

    IEnumerable<McpServerTool> CreateTools(CancellationToken lifetime) {
        List<McpServerTool> tools = [];
        void Add(string name, string description, Delegate handler) =>
            tools.Add(McpServerTool.Create(handler, new() { Name = name, Description = description }));

        async Task<CallToolResult> Call(McpServer server, CancellationToken ct, Func<string, object> action) {
            try {
                var value = await Dispatcher.UIThread.InvokeAsync(() => {
                    ct.ThrowIfCancellationRequested();
                    lifetime.ThrowIfCancellationRequested();
                    string id = server.SessionId ?? throw new UnauthorizedAccessException("Stateful HTTP session required.");
                    if (_peer != null && _peer != id) throw new UnauthorizedAccessException("Another session owns this pairing.");
                    if (_scene != null) Renew();
                    return action(id);
                });
                if (value is Task<object> pending) value = await pending;
                var frame = value as Frame;
                return AuthoringResponse.Create(frame?.Info ?? value, frame?.Png);
            } catch (Exception e) when (e is not OperationCanceledException) {
                return new() { IsError = true, Content = [new TextContentBlock { Text = e.Message }] };
            }
        }

        Task<CallToolResult> Use(McpServer server, CancellationToken ct, Func<LiveScene, object> action, bool write = false) =>
            Call(server, ct, _ => {
                if (_paused || !_tools.IsVisible) throw new InvalidOperationException("Editor paused or inactive.");
                var scene = _scene ?? throw new UnauthorizedAccessException("Call editor_attach and obtain permission first.");
                if (write && !_write) throw new UnauthorizedAccessException("Read-only connection.");
                if (write && Busy(scene)) throw new InvalidOperationException("Editor busy. Wait for input to finish.");
                scene.Sync();
                return action(scene);
            });
        void Read(string name, string description, Func<LiveScene, object> action) =>
            Add(name, description, (McpServer server, CancellationToken ct) => Use(server, ct, action));

        Add("editor_attach", "Request access. Show the returned pairing code to the user and repeat in this session after approval.",
            (McpServer server, CancellationToken ct) => Call(server, ct, id => {
                if (_paused || !_tools.IsVisible) throw new InvalidOperationException("Editor paused or inactive.");
                return Attach(id);
            }));
        Add("editor_detach", "Revoke this session's editor access.", (McpServer server, CancellationToken ct) => Call(server, ct, _ => {
            Revoke("助手已断开。");
            return new { detached = true };
        }));
        Read("editor_context", "Read revision, permission, busy state, displays and selection.", scene => {
            var surface = _workspace.ActiveLayer.Surface;
            return new { scene.Revision, scene = _session.Document.Id, busy = Busy(scene), canEdit = _write,
                displays = _workspace.Layers.Count, selection = Selection(), surface.Bounds.Width, surface.Bounds.Height };
        });
        Read("editor_selection", "Read selected elements without changing focus.", scene => new { scene.Revision, selection = Selection() });
        Add("editor_changes", "Changes since revision by author and affected records. Refresh tree if expired.",
            (McpServer s, CancellationToken ct, long revision) => Use(s, ct, scene => scene.Changes(revision)));
        Add("editor_diagnostics", SceneFrame.DiagnosticsHelp,
            (McpServer s, CancellationToken ct, string? target = null) =>
                Use(s, ct, scene => SceneFrame.Diagnostics(_workspace.ActiveLayer.Surface, scene.Revision, target)));
        Add("editor_capture", "Capture the live wallpaper only. Coordinates in DIP, pixel scale supplied.",
            (McpServer s, CancellationToken ct, int maxEdge = 1600) => Use(s, ct, scene => Measure(scene, maxEdge)));
        Add("editor_highlight", "Briefly outline an element without selecting it.",
            (McpServer s, CancellationToken ct, string target) => Use(s, ct, scene => Show(scene, target, false)));
        Add("editor_reveal", "Scroll the hierarchy to an element and outline it without changing selection. Use on request.",
            (McpServer s, CancellationToken ct, string target) => Use(s, ct, scene => Show(scene, target, true)));
        Add("script_describe", AuthoringScript.DescribeHelp,
            (McpServer s, CancellationToken ct, string? type = null, bool typescript = false, string[]? types = null, string? detail = null) =>
                Use(s, ct, _ => AuthoringScript.Describe(_session.Registry, type, typescript, types, detail)));
        async Task<object> Script(LiveScene scene, string code, long? revision, CancellationToken ct) {
            void Authorize() {
                lifetime.ThrowIfCancellationRequested();
                if (_scene != scene || _paused || !_tools.IsVisible || revision != null && !_write)
                    throw new UnauthorizedAccessException("Script permission revoked.");
                if (revision != null && Busy(scene)) throw new InvalidOperationException("Editor busy.");
            }
            var result = await scene.ScriptAsync(code, revision, Authorize, ct);
            if (revision != null) Activity(scene, "运行创作脚本");
            return result;
        }
        Add("script_evaluate", AuthoringScript.EvaluateHelp,
            (McpServer s, CancellationToken ct, string code) => Use(s, ct, scene => Script(scene, code, null, ct)));
        Add("script_execute", AuthoringScript.ExecuteHelp,
            (McpServer s, CancellationToken ct, long revision, string code) =>
                Use(s, ct, scene => Script(scene, code, revision, ct), write: true));
        Add("catalog_search", "Search the editor's loaded plugins and prefabs.",
            (McpServer s, CancellationToken ct, string query = "") => Use(s, ct, _ => Catalog.Search(_session.Registry, query)));
        Add("catalog_describe", Catalog.DescribeHelp,
            (McpServer s, CancellationToken ct, string? type = null, string[]? types = null, string? detail = null) =>
                Use(s, ct, _ => Catalog.Describe(_session.Registry, type, types, detail)));
        Read("scene_tree", "Read ordered element hierarchy, stable IDs and variables.", scene => scene.Tree(""));
        Add("scene_search", "Find elements by name or type.",
            (McpServer s, CancellationToken ct, string query) => Use(s, ct, scene => scene.Tree(query)));
        Add("scene_inspect", "Native scene JSON or one element with placement and child IDs. Defaults in catalog_describe.",
            (McpServer s, CancellationToken ct, string? target = null) => Use(s, ct, scene => scene.Inspect(target)));
        Read("scene_measure", "Transformed bounds in DIP on the active display.", scene => Measure(scene, null));
        Read("scene_validate", "Check references, parameters and modifier compatibility.", scene => {
            scene.Validate(_session.Document);
            return new { scene.Revision, valid = true };
        });
        Add("scene_patch", "One live undo step. Use your read revision. On conflict inspect and discuss, never blindly retry. " + PatchExecutor.Help,
            (McpServer s, CancellationToken ct, long revision, JsonObject[] operations) => Use(s, ct, scene => {
                var result = scene.Patch(revision, operations);
                Activity(scene, $"{operations.Length} 项操作 · {operations[0]["op"]}");
                return result;
            }, write: true));
        void Replay(string name, bool redo) => Add(name, "Replay only your own top history entry.",
            (McpServer s, CancellationToken ct, long revision) => Use(s, ct, scene => {
                var result = scene.Replay(revision, redo);
                Activity(scene, redo ? "重做" : "撤销");
                return result;
            }, write: true));
        Replay("scene_undo", false);
        Replay("scene_redo", true);
        return tools;
    }

    void UpdateTip() {
        var state = _paused ? "已暂停" : _scene != null ? (_write ? "允许编辑" : "只读") :
            _code != null ? "请求配对" : _listener != null ? "等待连接" : "与本机助手协作";
        var title = $"MCP 协作 · {state}";
        Avalonia.Automation.AutomationProperties.SetName(_tools.CollaborationButton, title);
        ToolTip.SetTip(_tools.CollaborationButton, _scene != null && _tools.PeerActivity.Text is { Length: > 0 } activity
            ? $"{title}\n{activity}" : title);
    }

    void Activity(LiveScene scene, string action) {
        _tools.PeerActivity.Text = $"助手 · {action} · r{scene.Revision}";
        UpdateTip();
    }

    Frame Measure(LiveScene scene, int? maxEdge) {
        var surface = _workspace.ActiveLayer.Surface;
        surface.UpdateLayout();
        var size = surface.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) throw new InvalidOperationException("No live frame.");
        double scale = maxEdge == null ? 1 : Math.Min(1, Math.Clamp(maxEdge.Value, 64, 2048) / Math.Max(size.Width, size.Height));
        var png = maxEdge == null ? null : SceneFrame.Capture(surface,
            (int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), scale: scale);
        return new(new { scene.Revision, size.Width, size.Height, scale, elements = SceneFrame.Measure(surface) }, png);
    }

    object Show(LiveScene scene, string target, bool reveal) {
        var element = scene.Element(target);
        if (reveal) {
            if (Busy(scene)) throw new InvalidOperationException("Editor busy.");
            _tools.RevealElement(element);
        }
        ClearMarkers();
        foreach (var layer in _workspace.Layers) {
            if (layer.Surface.FindHost(element.Id) is not { } host) continue;
            var rect = new Rect(host.Bounds.Size).TransformToAABB(layer.Transform(host));
            var marker = new Border { Width = rect.Width, Height = rect.Height, BorderThickness = new Thickness(2),
                BorderBrush = Brushes.DeepSkyBlue, IsHitTestVisible = false };
            Canvas.SetLeft(marker, rect.X);
            Canvas.SetTop(marker, rect.Y);
            layer.Overlay.Children.Add(marker);
            _markers.Add((layer.Overlay, marker));
        }
        _timer.Start();
        return new { scene.Revision, element.Id };
    }

    void ClearMarkers() {
        _timer.Stop();
        foreach (var (overlay, marker) in _markers) overlay.Children.Remove(marker);
        _markers.Clear();
    }

    void Revoke(string? status) {
        _expiry.Stop();
        _scene?.Dispose();
        _scene = null;
        _peer = _code = null;
        _write = _paused = false;
        PressedPointer = null;
        ClearMarkers();
        _tools.PeerActivity.Text = status;
        Update();
    }

    void Stop(string? status = null) {
        _listener?.Cancel();
        _listener = null;
        _ready = false;
        Revoke(status);
    }

    public void Dispose() => Stop();
}
