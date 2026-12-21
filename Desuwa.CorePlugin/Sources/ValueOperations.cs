using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Driving.DriverValue;
using static Desuwa.Framework.Driving.DriverSourceScope;
using static Desuwa.Framework.Runtime.PresentationActivity;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

internal static class ValueOperations {
    internal static void Register(PluginBuilder builder) {
        Register(builder, Kind.Number, "number");
        Register(builder, Kind.Bool, "bool");
        Register(builder, Kind.Color, "color");
        Register(builder, Kind.String, "string");
    }

    static void Register(PluginBuilder builder, Kind kind, string suffix) {
        var value = new DriverParameter("value", "值", DefaultFor(kind), UseSlotUnits: kind == Kind.Number ? static _ => true : null);
        builder.DriverSource(new("desuwa.core:value-" + suffix, "值", Surface, kind, OnChange,
            Parameters: [value], Icon: "NumberSymbol", PreferInline: true, Category: "输入",
            Initialize: kind == Kind.Number ? InitializeNumber : null), _ => new Literal(value));

        BlendOperations.Register(builder, kind, suffix);
        builder.DriverSource(new("desuwa.core:if-" + suffix, "条件分支", Surface, kind, OnChange,
            InputKind: kind, Icon: "BranchFork", Category: "容器", Stacks: [
                new("condition", "条件", Kind.Bool, Kind.Bool, AlwaysEvaluate: true),
                new("then", "为真时", kind, kind),
                new("else", "为假时", kind, kind)
            ]), static _ => new Conditional());
    }

    static ValueDriver InitializeNumber(DriverSlot slot, ValueDriver d) => d with {
        Parameters = d.Parameters.SetItem("value", FromNumber(slot.DefaultAmount))
    };

    sealed class Literal(DriverParameter value) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return context.Operation.Parameter(value);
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
