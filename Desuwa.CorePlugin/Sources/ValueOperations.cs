using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Driving.DriverValue;
using static Desuwa.Framework.Driving.DriverSourceScope;
using static Desuwa.Framework.Runtime.PresentationActivity;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

internal static class ValueOperations {
    static readonly DriverParameter Factor = new("factor", "因子", FromNumber(1), Drivable: true);

    internal static void Register(PluginBuilder builder) {
        builder.DriverSource(new("desuwa.core:group", "编组", Surface, Kind.Number, OnChange,
            Input: DriverInput.Any, Icon: "Layer", Category: "容器", TransparentStack: "content",
            Stacks: [
                new("content", "内容", Kind.Number, Kind.Number, AllowRangeWrapping: true,
                    CanUnwrap: static d => d.Enabled && d.Stack("content").Count > 0, AlwaysEvaluate: true)
            ]), static _ => new Group());
        builder.DriverSource(new("desuwa.core:vector2-split", "拆轴", Surface, Kind.Vector2, OnChange,
            Input: Kind.Vector2, Icon: "BranchFork", Category: "容器", Stacks: [
                new("x", "X", Kind.Number, Kind.Number, AlwaysEvaluate: true),
                new("y", "Y", Kind.Number, Kind.Number, AlwaysEvaluate: true)
            ]), static _ => new Split());
        builder.DriverSource(new("desuwa.core:vector2-scale", "数乘", Surface, Kind.Vector2, OnChange,
            Input: Kind.Vector2, Parameters: [Factor], Icon: "NumberSymbol", Category: "处理",
            Summary: static d => $"× {d.Parameter(Factor)}"), static _ => new Scale());
        Register(builder, Kind.Number, "number");
        Register(builder, Kind.Vector2, "vector2");
        Register(builder, Kind.Bool, "bool");
        Register(builder, Kind.Color, "color");
        Register(builder, Kind.String, "string");
    }

    static void Register(PluginBuilder builder, Kind kind, string suffix) {
        var mode = BlendOperations.ModeFor(kind);
        var value = new DriverParameter("value", "值", DefaultFor(kind),
            UseSlotUnits: kind is Kind.Number or Kind.Vector2 ? d => d.Parameter(mode).AsString() is not ("multiply" or "divide" or "relativeMultiply") : null,
            Drivable: true);
        builder.DriverSource(new("desuwa.core:value-" + suffix, "值", Surface, kind, OnChange,
            Input: DriverInput.None, Parameters: [mode, value], Icon: "NumberSymbol", Category: "输入",
            Resolve: d => new(d.Parameter(mode).AsString() == "override" ? DriverInput.None : kind, kind),
            Summary: d => $"{BlendOperations.ModeLabel(mode, d)} {d.Parameter(value)}"), _ => new Literal(mode, value));

        BlendOperations.Register(builder, kind, suffix);
        builder.DriverSource(new("desuwa.core:if-" + suffix, "条件分支", Surface, kind, OnChange,
            Input: kind, Icon: "BranchFork", Category: "容器", Stacks: [
                new("condition", "条件", Kind.Bool, Kind.Bool, AlwaysEvaluate: true),
                new("then", "为真时", kind, kind),
                new("else", "为假时", kind, kind)
            ]), static _ => new Conditional());
    }

    sealed class Literal(DriverParameter mode, DriverParameter value) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return BlendOperations.Apply(context, context.Parameter(mode).AsString(), context.Parameter(value));
        }

        public void Dispose() { }
    }

    sealed class Split : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var input = context.Input.AsVector();
            var x = context.EvaluateStack("x", FromNumber(input.X));
            var y = context.EvaluateStack("y", FromNumber(input.Y));
            return FromVector(new(x.AsNumber(), y.AsNumber()));
        }

        public void Dispose() { }
    }

    sealed class Scale : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var result = context.Input.AsVector() * context.Parameter(Factor).AsNumber();
            if (double.IsFinite(result.X) && double.IsFinite(result.Y)) return FromVector(result);
            context.Warn("计算结果溢出，已跳过");
            return context.Input;
        }

        public void Dispose() { }
    }

    sealed class Group : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return context.EvaluateStack("content", context.Input);
        }

        public void Dispose() { }
    }

    sealed class Conditional : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            bool condition = context.EvaluateStack("condition", False).AsBool();
            return context.EvaluateStack(condition ? "then" : "else", context.Input);
        }

        public void Dispose() { }
    }
}
