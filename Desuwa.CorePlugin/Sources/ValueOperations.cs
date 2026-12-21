using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Driving.DriverValue;
using static Desuwa.Framework.Driving.DriverSourceScope;
using static Desuwa.Framework.Runtime.PresentationActivity;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

internal static class ValueOperations {
    internal static void Register(PluginBuilder builder) {
        builder.DriverSource(new("desuwa.core:group", "编组", Surface, Kind.Number, OnChange,
            Input: DriverInput.Any, Icon: "Layer", Category: "容器", TransparentStack: "content",
            Stacks: [
                new("content", "内容", Kind.Number, Kind.Number, AllowRangeWrapping: true,
                    CanUnwrap: static d => d.Enabled && d.Stack("content").Count > 0, AlwaysEvaluate: true)
            ]), static _ => new Group());
        Register(builder, Kind.Number, "number");
        Register(builder, Kind.Bool, "bool");
        Register(builder, Kind.Color, "color");
        Register(builder, Kind.String, "string");
    }

    static void Register(PluginBuilder builder, Kind kind, string suffix) {
        var mode = BlendOperations.ModeFor(kind);
        var value = new DriverParameter("value", "值", DefaultFor(kind),
            UseSlotUnits: kind == Kind.Number ? d => d.Parameter(mode).AsString() is not ("multiply" or "divide" or "relativeMultiply") : null,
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
