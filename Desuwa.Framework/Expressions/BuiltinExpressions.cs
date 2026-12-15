using System.Globalization;
using Desuwa.Framework.Properties;
using static Desuwa.Framework.Expressions.ExpressionType;

namespace Desuwa.Framework.Expressions;

internal static class BuiltinExpressions {
    internal const string Day = "core.day";
    internal const string CurveId = "core.curve";
    internal const string Clock = "core.clock";

    internal static readonly ExpressionSymbol DaySymbol = new(Day, "一天进度", Number, default);

    internal static readonly ExpressionFunction[] Functions = [
        new(new(CurveId, "曲线", Number, [Number, Curve]), (args, _) => {
            var keys = ((CurveLiteral)args[1]).Keys;
            var phase = N(args[0]);
            // Normalized phase wraps; 1 is the same observation point as 0.
            var minute = (int)Math.Round((phase - Math.Floor(phase)) * PropertyFrame.MinutesPerDay) % PropertyFrame.MinutesPerDay;
            return new NumberLiteral(NumberProperty.Sample(keys, minute));
        }),
        new(new("core.time", "时刻", Text, [Text]), (args, clock) =>
            FormatTime(clock, ((TextLiteral)args[0]).Value), UsesClock: true),
        new(new("core.percent", "百分比", Text, [Number]), (args, _) =>
            new TextLiteral(N(args[0]).ToString("0.#%", CultureInfo.CurrentCulture))),
        new(new("core.string", "文字", Text, [Number]), (args, _) =>
            new TextLiteral(N(args[0]).ToString("0.###", CultureInfo.CurrentCulture))),
        new(new("core.lerp", "混合", Number, [Number, Number, Number]), (args, _) =>
            Finite(double.Lerp(N(args[0]), N(args[1]), Math.Clamp(N(args[2]), 0, 1)))),
        Binary("core.add", "加", (a, b) => a + b),
        Binary("core.subtract", "减", (a, b) => a - b),
        Binary("core.multiply", "乘", (a, b) => a * b),
        Binary("core.divide", "除", (a, b) => a / b),
        new(new("core.negate", "相反数", Number, [Number]), (args, _) => new NumberLiteral(-N(args[0]))),
        new(new("core.concat", "拼接", Text, [Text, Text]), (args, _) =>
            new TextLiteral(((TextLiteral)args[0]).Value + ((TextLiteral)args[1]).Value))
    ];

    static ExpressionFunction Binary(string id, string name, Func<double, double, double> op) =>
        new(new(id, name, Number, [Number, Number]), (args, _) => Finite(op(N(args[0]), N(args[1]))));

    static double N(ExpressionLiteral value) => ((NumberLiteral)value).Value;
    static NumberLiteral? Finite(double value) => double.IsFinite(value) ? new NumberLiteral(value) : null;

    static TextLiteral? FormatTime(DateTimeOffset clock, string format) {
        try {
            return new TextLiteral(clock.ToString(format, CultureInfo.CurrentCulture));
        } catch (FormatException) {
            // Format text is user input, not a broken runtime.
            return null;
        }
    }
}
