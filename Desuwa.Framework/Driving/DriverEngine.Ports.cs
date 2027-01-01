using Avalonia;
using Avalonia.Input;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Driving;

internal sealed partial class DriverEngine {
    readonly Dictionary<Guid, HostObserver> _hosts = [];
    bool _hasBoundPorts;

    void UpdateHosts() {
        bool bound = _board.Nodes.Any(n => n.HostId.HasValue);
        if (_hasBoundPorts != bound) {
            if (bound) _surface.ChildrenChanged += HostsChanged;
            else _surface.ChildrenChanged -= HostsChanged;
            _hasBoundPorts = bound;
        }
        foreach (var (id, observer) in _hosts) {
            if (_surface.FindHost(id) == observer.Host && _board.Nodes.Any(n => n.HostId == id)) continue;
            observer.Dispose();
            _hosts.Remove(id);
        }
        foreach (var node in _board.Nodes) {
            if (node.HostId is not { } id || _hosts.ContainsKey(id) || _surface.FindHost(id) is not { } host) continue;
            _hosts.Add(id, new HostObserver(this, host));
        }
    }

    internal void HostsChanged() {
        if (!_hasBoundPorts || _disposed) return;
        UpdateHosts();
        RefreshDemand();
        Step(0);
    }

    bool Available(Guid output) => !_ports.TryGetValue(output, out var node) || node.HostId is not { } id ||
        _hosts.TryGetValue(id, out var observer) && (observer.Host.Context.IsPaused == false || _surface.IsPaused);

    sealed class HostObserver : IPreviewPointerTarget, IDisposable {
        readonly DriverEngine _engine;
        public ElementHost Host { get; }
        public Visual Layer => Host;
        internal bool Needed;
        bool _observed, _preview;
        internal bool Hovered => _observed && (_preview || Host.IsPointerOver);

        internal HostObserver(DriverEngine engine, ElementHost host) {
            _engine = engine;
            Host = host;
            host.Context.PausedChanged += Changed;
        }

        void Changed(bool paused) {
            if (_engine._disposed || _engine._surface.IsPaused) return;
            _engine.RefreshDemand();
            _engine.Step(0);
        }

        public void SetPreviewPointerOver(bool over) {
            if (!_observed || over == _preview) return;
            _preview = over;
            _engine.Step(0);
        }

        void PointerChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
            if (e.Property == InputElement.IsPointerOverProperty) _engine.Step(0);
        }

        internal void Observe(bool value) {
            if (value == _observed) return;
            _observed = value;
            if (value) {
                Host.PropertyChanged += PointerChanged;
                _engine._surface.ObservePointer(this);
            } else {
                _preview = false;
                Host.PropertyChanged -= PointerChanged;
                _engine._surface.ForgetPointer(this);
            }
        }

        public void Dispose() {
            Host.Context.PausedChanged -= Changed;
            Observe(false);
        }
    }
}
