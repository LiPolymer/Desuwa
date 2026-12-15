using System.Globalization;
using System.Text;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Expressions;

/// <summary>Program inputs and expression edits are local to one SceneSession. Scene variables are definitions, not samples.</summary>
public sealed class SceneExpressions : IDisposable {
    readonly SceneDocument _document;
    readonly DayProgress _day;
    readonly TimeProvider _time;
    readonly Dictionary<string, ExpressionLiteral> _inputs;
    readonly Dictionary<string, ExpressionFunction> _functions;
    readonly Dictionary<Guid, Cached> _cache = [];
    readonly HashSet<Guid> _evaluating = [];
    readonly List<Observer> _observers = [];
    bool _listeningDay;
    DateTimeOffset _clock;
    (Guid Id, ExpressionNode Body)? _draft;

    internal SceneExpressions(SceneDocument document, PluginRegistry registry, DayProgress day, TimeProvider time) {
        _document = document;
        _day = day;
        _time = time;
        _inputs = registry.ExpressionInputs.ToDictionary(x => x.Symbol.Id, x => x.Initial, StringComparer.Ordinal);
        _functions = BuiltinExpressions.Functions.Concat(registry.ExpressionFunctions)
            .ToDictionary(x => x.Symbol.Id, StringComparer.Ordinal);
        Symbols = [BuiltinExpressions.DaySymbol, .. registry.ExpressionInputs.Select(x => x.Symbol),
            .. _functions.Values.Select(x => x.Symbol)];
        _clock = SampleClock();
        document.VariableChanged += OnVariableChanged;
    }

    public IReadOnlyList<SceneVariable> Variables => _document.Variables;
    public IReadOnlyList<ExpressionSymbol> Symbols { get; }
    public event Action? DefinitionsChanged;

    internal DayProgress Day => _day;
    public PropertyFrame Frame => _day.SampleFrame with { Expressions = this };

    public string? SaveVariable(Guid id, string name, ExpressionNode body) {
        if (!ExpressionSymbol.ValidName(name))
            return "变量名可以用汉字、字母、数字或下划线，不以数字开头。";
        if (Symbols.Any(x => x.Name == name) || Variables.Any(x => x.Id != id && x.Name == name))
            return $"「{name}」已经存在。";
        var previous = Find(id);
        if (previous != null && previous.Body.Type != body.Type)
            return "不能更改已有变量的类型。";
        if (DependenciesOf(body).Variables.Contains(id))
            return $"「{name}」不能依赖自身（包括间接引用）。";
        _document.SetVariable(new SceneVariable(id, name, body));
        return null;
    }

    internal SceneVariable? Find(Guid id) => Variables.FirstOrDefault(x => x.Id == id);

    // Called only by the graphical authoring transaction, never by the decoder.
    internal void Preview(Guid id, ExpressionNode? body) {
        _draft = body == null ? null : (id, body);
        NotifyVariable(id);
    }

    // Retiming/revaluing nodes cannot alter the call signature or dependencies.
    internal void CommitCurve(Guid id, CallExpression body) =>
        _document.SetVariable(Find(id)! with { Body = body });

    public double ReadNumber(ExpressionNode expression, double fallback) =>
        Evaluate(expression) is NumberLiteral n ? n.Value : fallback;

    public string? ReadText(ExpressionNode expression) => (Evaluate(expression) as TextLiteral)?.Value;

    public string ReadText(ExpressionNode expression, string fallback) => ReadText(expression) ?? fallback;

    public string Describe(ExpressionNode expression) => Evaluate(expression) switch {
        NumberLiteral n => n.Value.ToString("0.###", CultureInfo.CurrentCulture),
        TextLiteral s => s.Value,
        CurveLiteral c => $"{c.Keys.Length} 个关键点",
        _ => "无法求值（存在缺失引用或无效参数）"
    };

    /// <summary>Publish a registered program input on the scene UI thread. This is not a document edit.</summary>
    public void Publish(string id, ExpressionLiteral value) {
        var previous = _inputs[id];
        if (previous.Type != value.Type || (value is NumberLiteral n && !double.IsFinite(n.Value)))
            throw new ArgumentException("The sample must match the registered input type.", nameof(value));
        if (previous == value)
            return;
        _inputs[id] = value;
        Notify(d => d.Inputs.Contains(id));
    }

    public IDisposable Observe(ExpressionNode expression, Action update) {
        var observer = new Observer(this, expression, DependenciesOf(expression), update);
        _observers.Add(observer);
        ListenToDay();
        return observer;
    }

    void Unsubscribe(Observer observer) {
        _observers.Remove(observer);
        ListenToDay();
    }

    void ListenToDay() {
        var needed = _observers.Any(x => x.Dependencies.UsesTime);
        if (_listeningDay == needed)
            return;
        _listeningDay = needed;
        if (needed) {
            _day.Changed += OnDayChanged;
            OnDayChanged();
        } else {
            _day.Changed -= OnDayChanged;
        }
    }

    DateTimeOffset SampleClock() {
        var now = _time.GetLocalNow();
        return new DateTimeOffset(now.Date.AddMinutes(_day.Current.Minute), now.Offset);
    }

    void OnDayChanged() {
        var next = SampleClock();
        if (next == _clock)
            return;
        _clock = next;
        Notify(d => d.UsesTime);
    }

    void OnVariableChanged(Guid id) {
        NotifyVariable(id);
        DefinitionsChanged?.Invoke();
    }

    void NotifyVariable(Guid id) => Notify(d => d.Variables.Contains(id), definitionsChanged: true);

    void Notify(Func<Dependencies, bool> affected, bool definitionsChanged = false) {
        foreach (var id in _cache.Where(x => affected(x.Value.Dependencies)).Select(x => x.Key).ToArray())
            _cache.Remove(id);
        var observers = _observers.Where(x => affected(x.Dependencies)).ToArray();
        if (definitionsChanged) {
            foreach (var observer in observers)
                observer.Dependencies = DependenciesOf(observer.Expression);
            ListenToDay();
        }
        foreach (var observer in observers)
            observer.Update();
    }

    ExpressionLiteral? Evaluate(ExpressionNode expression) {
        if (!_listeningDay) {
            // A one-off read has no scheduled input subscription.
            var next = SampleClock();
            if (next != _clock) {
                _clock = next;
                foreach (var id in _cache.Where(x => x.Value.Dependencies.UsesTime).Select(x => x.Key).ToArray())
                    _cache.Remove(id);
            }
        }
        return Resolve(expression);
    }

    ExpressionLiteral? Resolve(ExpressionNode expression) {
        var result = expression switch {
            ExpressionLiteral literal => literal,
            VariableUse variable => ResolveVariable(variable.Id),
            InputUse { Id: BuiltinExpressions.Day } => new NumberLiteral((_clock.Hour * 60 + _clock.Minute) / (double)PropertyFrame.MinutesPerDay),
            InputUse input => _inputs.GetValueOrDefault(input.Id),
            CallExpression call => Invoke(call),
            TextTemplate text => RenderTemplate(text),
            _ => null
        };
        return result?.Type == expression.Type && (result is not NumberLiteral n || double.IsFinite(n.Value))
            ? result : null;
    }

    ExpressionNode? VariableBody(Guid id) => _draft is { } edit && edit.Id == id ? edit.Body : Find(id)?.Body;

    ExpressionLiteral? ResolveVariable(Guid id) {
        if (_cache.TryGetValue(id, out var cached))
            return cached.Value;
        var body = VariableBody(id);
        if (body == null || !_evaluating.Add(id))
            return null; // Missing references and hand-edited cycles retain the authored AST.
        try {
            var value = Resolve(body);
            var dependencies = DependenciesOf(body);
            dependencies.Variables.Add(id);
            _cache[id] = new Cached(dependencies, value);
            return value;
        } finally {
            _evaluating.Remove(id);
        }
    }

    ExpressionLiteral? Invoke(CallExpression call) {
        if (!_functions.TryGetValue(call.Id, out var function) ||
            function.Symbol.Parameters.Length != call.Arguments.Length || function.Symbol.Type != call.Type)
            return null;
        var args = new ExpressionLiteral[call.Arguments.Length];
        for (int i = 0; i < args.Length; i++) {
            var value = Resolve(call.Arguments[i]);
            if (value == null || value.Type != function.Symbol.Parameters[i])
                return null;
            args[i] = value;
        }
        return function.Invoke(args, _clock);
    }

    TextLiteral? RenderTemplate(TextTemplate text) {
        var result = new StringBuilder();
        foreach (var part in text.Parts) {
            switch (Resolve(part)) {
                case TextLiteral s: result.Append(s.Value); break;
                case NumberLiteral n: result.Append(n.Value.ToString("0.###", CultureInfo.CurrentCulture)); break;
                default: return null;
            }
        }
        return new TextLiteral(result.ToString());
    }

    Dependencies DependenciesOf(ExpressionNode expression) {
        var deps = new Dependencies();
        Visit(expression);
        return deps;

        void Visit(ExpressionNode node) {
            switch (node) {
                case VariableUse use when deps.Variables.Add(use.Id):
                    if (VariableBody(use.Id) is { } body)
                        Visit(body);
                    break;
                case InputUse input:
                    deps.Inputs.Add(input.Id);
                    break;
                case CallExpression call:
                    if (_functions.GetValueOrDefault(call.Id)?.UsesClock == true)
                        deps.Inputs.Add(BuiltinExpressions.Clock);
                    foreach (var arg in call.Arguments)
                        Visit(arg);
                    break;
                case TextTemplate text:
                    foreach (var part in text.Parts)
                        Visit(part);
                    break;
            }
        }
    }

    public void Dispose() {
        _document.VariableChanged -= OnVariableChanged;
        if (_listeningDay)
            _day.Changed -= OnDayChanged;
        _listeningDay = false;
        _observers.Clear();
        _cache.Clear();
    }

    sealed class Dependencies {
        internal HashSet<string> Inputs { get; } = new(StringComparer.Ordinal);
        internal HashSet<Guid> Variables { get; } = [];
        internal bool UsesTime => Inputs.Contains(BuiltinExpressions.Day) || Inputs.Contains(BuiltinExpressions.Clock);
    }

    sealed record Cached(Dependencies Dependencies, ExpressionLiteral? Value);

    sealed class Observer(SceneExpressions owner, ExpressionNode expression, Dependencies dependencies, Action update) : IDisposable {
        internal ExpressionNode Expression { get; } = expression;
        internal Dependencies Dependencies { get; set; } = dependencies;
        internal Action Update { get; } = update;
        public void Dispose() => owner.Unsubscribe(this);
    }
}
