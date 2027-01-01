using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Ponder;

namespace Desuwa.Ponder;

// Only the timeline owns scripted mounts. Opening an optional panel never changes lesson state.
internal sealed class PonderFixtures(Grid layer, Control inspector, IServiceProvider services, Action refreshClock) : IDisposable {
    readonly Stack<Mount> _manual = [];
    readonly List<Mount> _exiting = [];
    double _seconds;
    bool _interactive;
    Mount? _covered;
    readonly Dictionary<PonderFixture, Mount> _sources = [];

    sealed class Mount : IDisposable {
        readonly CancellationTokenSource _lifetime = new();
        readonly FloatingToolFrame _frame;
        readonly Grid _layer;
        readonly Viewbox _box;
        IDisposable? _binding;
        internal IEmbeddedToolSource? Source { get; }
        internal Control? Panel => _frame.BodyHost.Child;
        readonly TranslateTransform _slide = new();
        double _edge = 24;
        double _start, _fromX, _toX, _fromOpacity;
        bool _shown, _moving;
        internal bool IsMoving => _moving;
        internal bool IsShown => _shown;
        bool Interactive {
            set {
                _box.IsHitTestVisible = value;
                KeyboardNavigation.SetTabNavigation(_box, value ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
                if (!value && _box.IsKeyboardFocusWithin) TopLevel.GetTopLevel(_box)?.FocusManager?.Focus(null);
            }
        }

        internal Mount(Grid layer, string title, Size size, IEmbeddedToolSource? source, Action? close) {
            _layer = layer;
            Source = source;
            _frame = new FloatingToolFrame { Width = size.Width, Height = size.Height };
            _frame.Bind(Border.BackgroundProperty, _frame.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
            _frame.Caption.Text = title;
            _frame.DragRegion.Cursor = null;
            _frame.ResizeGrip.IsVisible = false;
            _frame.CloseTool.IsVisible = close != null;
            if (close != null) _frame.CloseTool.Click += (_, _) => { if (_shown) close(); };
            _box = new Viewbox { Child = _frame, Margin = new Thickness(10), Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly, RenderTransform = _slide,
                IsVisible = false, IsHitTestVisible = false, Opacity = 0 };
            layer.Children.Add(_box);
        }

        internal void Present(PonderFixture? fixture, IServiceProvider provider) {
            try {
                if (fixture?.Factory != null) {
                    var panel = fixture.Factory(new(provider, _lifetime.Token));
                    _frame.BodyHost.Child = panel;
                    _binding = panel as IDisposable;
                } else if (Source != null) {
                    _binding = Source.MountTool(panel => _frame.BodyHost.Child = panel, fixture?.FieldId);
                }
                if (Panel == null) throw new InvalidOperationException("找不到对应的属性工具，请检查当前教学目标。");
            } catch (Exception ex) {
                _frame.BodyHost.Child = new TextBlock { Text = ex.Message, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap };
            }
        }

        internal void Dock(PonderDock dock) {
            _box.HorizontalAlignment = dock switch {
                PonderDock.Left or PonderDock.TopLeft or PonderDock.BottomLeft => HorizontalAlignment.Left,
                PonderDock.Center => HorizontalAlignment.Center,
                _ => HorizontalAlignment.Right
            };
            _edge = _box.HorizontalAlignment == HorizontalAlignment.Left ? -24 : 24;
            _box.VerticalAlignment = dock switch {
                PonderDock.TopLeft or PonderDock.TopRight => VerticalAlignment.Top,
                PonderDock.BottomLeft or PonderDock.BottomRight => VerticalAlignment.Bottom,
                _ => VerticalAlignment.Center
            };
        }

        internal void Show(double seconds, bool shown, bool interactive, bool covered = false) {
            Interactive = shown && interactive;
            if (_shown == shown) return;
            _shown = shown;
            _start = seconds;
            _fromOpacity = _box.Opacity;
            _fromX = _box.IsVisible || _toX != 0 ? _slide.X : _edge;
            _toX = shown ? 0 : covered ? -_edge : _edge;
            _slide.X = _fromX;
            _box.IsVisible = true;
            _moving = true;
            if (!Motion.Enabled) Advance(seconds, true);
        }

        internal bool Advance(double seconds, bool snap) {
            if (!_moving) return true;
            double duration = (int)(_shown ? MotionDuration.Normal : MotionDuration.Fast) / 1000d;
            double t = snap ? 1 : Math.Clamp((seconds - _start) / duration, 0, 1);
            double slide = Motion.Ease(t, _shown ? MotionEase.Spring : MotionEase.Emphasized);
            double fade = Motion.Ease(t, _shown ? MotionEase.WindowEnter : MotionEase.WindowExit);
            _slide.X = _fromX + (_toX - _fromX) * slide;
            _box.Opacity = _fromOpacity + ((_shown ? 1 : 0) - _fromOpacity) * fade;
            _moving = t < 1;
            if (!_moving) _box.IsVisible = _shown;
            return !_moving;
        }

        public void Dispose() {
            _layer.Children.Remove(_box);
            _lifetime.Cancel();
            _lifetime.Dispose();
            _binding?.Dispose();
            _frame.BodyHost.Child = null;
        }
    }

    internal Control? Anchor(PonderFixture fixture, string? key) {
        if (!_sources.TryGetValue(fixture, out var mounted)) return null;
        return key == null ? mounted.Panel : (mounted.Panel as IToolAnchorProvider)?.FindAnchor(key);
    }

    // A child workbench depends on the parent's actual field bindings, even on a direct seek.
    Mount Ensure(PonderFixture fixture) {
        if (_sources.TryGetValue(fixture, out var existing)) return existing;
        var root = fixture.Parent != null ? Ensure(fixture.Parent).Panel : inspector;
        var source = fixture.Target is { } model ? root?.GetSelfAndLogicalDescendants().OfType<IEmbeddedToolSource>()
            .FirstOrDefault(s => s.MatchesTool(model, fixture.FieldId)) : null;
        if (source != null) ReleaseExitingSource(source);
        var mount = new Mount(layer, fixture.Title, fixture.Size, source, null);
        _sources.Add(fixture, mount);
        mount.Present(fixture, services);
        return mount;
    }

    internal void Sync(IReadOnlyDictionary<PonderFixture, PonderDock> fixtures, bool interactive, bool allowOpen,
        bool keepManual = false) {
        if (!keepManual) CloseManual();
        _interactive = allowOpen;
        layer.IsHitTestVisible = interactive || allowOpen;
        // Release dependents before their sources, including on a direct chapter jump.
        foreach (var (fixture, mounted) in _sources.OrderByDescending(pair => Depth(pair.Key))) {
            if (fixtures.ContainsKey(fixture) || fixtures.Keys.Any(child => DependsOn(child, fixture))) continue;
            _sources.Remove(fixture);
            Exit(mounted);
        }
        foreach (var (fixture, dock) in fixtures) Ensure(fixture).Dock(dock);
        foreach (var (fixture, mounted) in _sources) {
            mounted.Show(_seconds, mounted != _covered && fixtures.ContainsKey(fixture), interactive, covered: true);
        }
    }

    static int Depth(PonderFixture fixture) {
        int depth = 0;
        while (fixture.Parent != null) { depth++; fixture = fixture.Parent; }
        return depth;
    }

    static bool DependsOn(PonderFixture child, PonderFixture parent) {
        for (var ancestor = child.Parent; ancestor != null; ancestor = ancestor.Parent)
            if (ancestor == parent) return true;
        return false;
    }

    internal bool TryOpen(IEmbeddedToolSource source) {
        if (!_interactive) return false;
        if (_manual.Any(m => m.Source == source) || _sources.Values.Any(m => m.Source == source)) return true;
        if (_manual.TryPeek(out var top) && top.Panel is { } parent && source is Visual child && parent.IsVisualAncestorOf(child))
            top.Show(_seconds, false, false, covered: true);
        else CloseManual();
        foreach (var host in _sources.Values) {
            if (host.IsShown && host.Panel is { } panel && source is Visual view && panel.IsVisualAncestorOf(view)) {
                _covered = host;
                host.Show(_seconds, false, false, covered: true);
                break;
            }
        }
        ReleaseExitingSource(source);
        bool driver = source is Editor.DriverSlotButton;
        var mount = new Mount(layer, driver ? "驱动器" : "属性工具", driver ? new Size(438, 656) : new Size(380, 600), source, Pop);
        _manual.Push(mount);
        mount.Dock(PonderDock.Right);
        mount.Present(null, services);
        mount.Show(_seconds, true, true);
        refreshClock();
        return true;
    }

    internal void Pop() {
        Exit(_manual.Pop());
        if (_manual.TryPeek(out var previous)) previous.Show(_seconds, true, true);
        else RestoreCovered();
        refreshClock();
    }

    internal bool HasManual => _manual.Count != 0;
    internal bool IsMoving => _exiting.Count != 0 || _manual.Any(m => m.IsMoving) || _sources.Values.Any(m => m.IsMoving);

    void RestoreCovered() {
        _covered?.Show(_seconds, true, true);
        _covered = null;
    }

    void CloseManual() {
        while (_manual.TryPop(out var mount)) Exit(mount);
        RestoreCovered();
    }

    void Exit(Mount mount) {
        mount.Show(_seconds, false, false);
        if (Motion.Enabled) _exiting.Add(mount);
        else mount.Dispose();
    }

    // A tool source can own only one live panel. Release its children first on rapid reopen.
    void ReleaseExitingSource(IEmbeddedToolSource source) {
        for (int i = 0; i < _exiting.Count; i++) {
            if (_exiting[i].Source != source) continue;
            ReleaseExits(i + 1);
            return;
        }
    }

    void ReleaseExits(int count) {
        for (int i = 0; i < count; i++) _exiting[i].Dispose();
        _exiting.RemoveRange(0, count);
    }

    internal void Advance(double seconds, bool snap) {
        _seconds = seconds;
        foreach (var mount in _sources.Values) mount.Advance(seconds, snap);
        foreach (var mount in _manual) mount.Advance(seconds, snap);
        int finished = 0;
        for (int i = 0; i < _exiting.Count; i++) {
            if (_exiting[i].Advance(seconds, snap) && i == finished) finished++;
        }
        if (finished > 0) ReleaseExits(finished);
    }

    public void Dispose() {
        CloseManual();
        ReleaseExits(_exiting.Count);
        foreach (var pair in _sources.OrderByDescending(pair => Depth(pair.Key))) pair.Value.Dispose();
        _sources.Clear();
    }
}
