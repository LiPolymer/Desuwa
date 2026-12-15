using System.Collections.Immutable;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Editing;

// A plot edits one sequence. The target decides whether the sequence belongs
// to an old property track or to an argument of a typed function call.
internal sealed class DayCurveTarget(string label, double minimum, double maximum, double step,
    double displayScale, string unit, Func<ImmutableArray<DayKey>> read,
    Action<ImmutableArray<DayKey>?> audition, Action<ImmutableArray<DayKey>> write) {
    ImmutableArray<DayKey>? _draft;

    internal string Label => label;
    internal double Minimum => minimum;
    internal double Maximum => maximum;
    internal double Step => step;
    internal double DisplayScale => displayScale;
    internal string Unit => unit;
    internal ImmutableArray<DayKey> Keys => read();
    internal ImmutableArray<DayKey> Points => _draft ?? Keys;
    internal ImmutableArray<DayKey>? Draft => _draft;
    internal event Action? Changed;

    internal void Preview(ImmutableArray<DayKey>? keys) {
        _draft = keys;
        audition(keys);
        Changed?.Invoke();
    }

    internal void Commit(ImmutableArray<DayKey> keys) {
        write(keys);
        Changed?.Invoke();
    }

    internal static DayCurveTarget ForProperty(NumberProperty field, DayProgress day) =>
        new(field.Label, field.Minimum, field.Maximum, field.Step, field.DisplayScale, field.Unit,
            () => field.Keys, keys => day.Draft = keys is { } draft ? new DayDraft(field, draft) : null,
            keys => field.Replace(field.Literal, keys));

    internal static bool HasVisualArgument(ExpressionNode node) =>
        node is CallExpression { Id: BuiltinExpressions.CurveId, Arguments: [InputUse { Id: BuiltinExpressions.Day }, CurveLiteral] };

    internal static DayCurveTarget ForVariable(SceneVariable variable, SceneExpressions scope, Action<ExpressionNode> edited) {
        CallExpression Read() => (CallExpression)scope.Find(variable.Id)!.Body;
        ImmutableArray<DayKey> Keys() => ((CurveLiteral)Read().Arguments[1]).Keys;
        CallExpression Replace(ImmutableArray<DayKey> keys) {
            var call = Read();
            return call with { Arguments = call.Arguments.SetItem(1, new CurveLiteral(keys)) };
        }
        double minimum = Math.Min(0, Keys().Min(x => x.Value));
        double maximum = Math.Max(1, Keys().Max(x => x.Value));
        return new(variable.Name, minimum, maximum, (maximum - minimum) / 100, 1, "",
            Keys, keys => scope.Preview(variable.Id, keys is { } draft ? Replace(draft) : null),
            keys => {
                var expression = Replace(keys);
                scope.CommitCurve(variable.Id, expression);
                edited(expression);
            });
    }
}
