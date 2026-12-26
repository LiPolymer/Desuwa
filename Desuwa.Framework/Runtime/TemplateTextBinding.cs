using System.Text;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Runtime;

/// <summary>Presentation-only consumer. Variable values are literal, never parsed as another template.</summary>
public sealed class TemplateTextBinding : IDisposable {
    readonly ElementContext _context;
    readonly DriverEngine _engine;
    readonly Action _changed;
    IDisposable? _watch;
    TemplateText.Reference[] _refs = [];
    DriverValue?[] _values = [];
    public string Source { get; private set; } = string.Empty;

    public TemplateTextBinding(ElementContext context, Action changed) {
        _context = context;
        _engine = context.Surface.Drivers;
        _changed = changed;
        context.PausedChanged += OnPaused;
    }

    public void SetSource(string source) {
        if (Source == source) return;
        Source = source;
        var next = TemplateText.Parse(source);
        bool same = next.Length == _refs.Length;
        for (int i = 0; same && i < next.Length; i++) same = next[i].Id == _refs[i].Id;
        _refs = next;
        if (same) return;
        _values = new DriverValue?[next.Length];
        Rebind();
    }

    // Transform only literal spans (e.g. clock formats), never text contributed by a variable.
    public string Render(Func<string, string>? transformLiteral = null) {
        if (_refs.Length == 0) return transformLiteral?.Invoke(Source) ?? Source;
        var result = new StringBuilder();
        int offset = 0;
        void AppendLiteral(int end) {
            if (end == offset) return;
            if (transformLiteral == null) result.Append(Source, offset, end - offset);
            else result.Append(transformLiteral(Source[offset..end]));
        }
        for (int i = 0; i < _refs.Length; i++) {
            AppendLiteral(_refs[i].Start);
            result.Append(_values[i]?.AsString() ?? "[缺失变量]");
            offset = _refs[i].Start + TemplateText.Length;
        }
        AppendLiteral(Source.Length);
        return result.ToString();
    }

    void OnPaused(bool paused) {
        if (_refs.Length == 0) return;
        Rebind();
        if (!paused) _changed();
    }

    void Rebind() {
        Stop();
        if (_refs.Length == 0) return;
        if (!_context.IsPaused) {
            _watch = _engine.WatchVariables(_refs.Select(r => r.Id).Distinct());
            _engine.VariablesSampled += Sampled;
        }
        ReadValues();
    }

    bool ReadValues() {
        bool dirty = false;
        for (int i = 0; i < _refs.Length; i++) {
            DriverValue? next = _engine.TryGetVariableValue(_refs[i].Id, out var value) ? value : null;
            if (_values[i] == next) continue;
            _values[i] = next;
            dirty = true;
        }
        return dirty;
    }

    void Sampled() {
        if (ReadValues()) _changed();
    }

    void Stop() {
        _engine.VariablesSampled -= Sampled;
        _watch?.Dispose();
        _watch = null;
    }

    public void Dispose() {
        _context.PausedChanged -= OnPaused;
        Stop();
    }
}
