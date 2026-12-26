using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Assets;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;
using static Desuwa.Framework.Driving.DriverValue;
using static Desuwa.Framework.Runtime.PresentationActivity;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

public sealed class GroupDriver : Driver {
    public DriverStack Content { get; } = new();
}

public sealed class SplitDriver : Driver {
    public DriverStack X { get; } = new();
    public DriverStack Y { get; } = new();
}

public sealed partial class ScaleDriver : Driver {
    [ObservableProperty] public partial double Factor { get; set; } = 1;
}

public abstract partial class LiteralDriver<T>(T initial) : OperandDriver {
    [ObservableProperty] public partial T Value { get; set; } = initial;
}

public sealed class NumberDriver() : LiteralDriver<double>(0) { }
public sealed class VectorDriver() : LiteralDriver<Vector>(default) { }
public sealed class BoolDriver() : LiteralDriver<bool>(false) { }
public sealed class ColorDriver() : LiteralDriver<Color>(Colors.White) { }
public sealed class StringDriver() : LiteralDriver<string>("") { }

public sealed partial class ImageSourceDriver : Driver {
    internal static readonly ModelField<FileReference?> File = new("source", "图片", Properties.File(MediaFiles.ImageSlot), null);
    [ObservableProperty] public partial FileReference? Source { get; set; }
}

public sealed class ConditionalDriver<T> : Driver {
    public DriverStack Condition { get; } = new();
    public DriverStack Then { get; } = new();
    public DriverStack Else { get; } = new();
}

internal static class ValueOperations {
    static readonly ModelField<double> Factor = new("factor", "因子", Properties.Number, 1, drivable: true);

    internal static void Register(PluginBuilder builder) {
        builder.Driver<GroupDriver>("group")
            .Catalog("编组", "容器", static () => new FluentIcon { Icon = FluentGlyph.Layer, FontSize = 14 }).Input(DriverInput.Any).Output(Kind.Number).Activity(OnChange)
            .Stack(new("content", "内容", Kind.Number, Kind.Number, AllowRangeWrapping: true,
                CanUnwrap: static d => d.IsEnabled && ((GroupDriver)d).Content.Operations.Count > 0, AlwaysEvaluate: true),
                static d => d.Content)
            .Transparent("content")
            .Runtime(static (_, _) => new Group());
        builder.Driver<SplitDriver>("vector2-split")
            .Catalog("拆轴", "容器", static () => new FluentIcon { Icon = FluentGlyph.BranchFork, FontSize = 14 }).Input(Kind.Vector2).Output(Kind.Vector2).Activity(OnChange)
            .Stack(new("x", "X", Kind.Number, Kind.Number, AlwaysEvaluate: true), static d => d.X)
            .Stack(new("y", "Y", Kind.Number, Kind.Number, AlwaysEvaluate: true), static d => d.Y)
            .Runtime(static (_, _) => new Split());
        builder.Driver<ScaleDriver>("vector2-scale")
            .Catalog("数乘", "处理", static () => new FluentIcon { Icon = FluentGlyph.NumberSymbol, FontSize = 14 }).Input(Kind.Vector2).Output(Kind.Vector2).Activity(OnChange)
            .Field(Factor, static d => d.Factor, static (d, v) => d.Factor = v)
            .Summary(static d => $"×{FromNumber(d.Factor)}")
            .Runtime(static (_, _) => new Scale());
        Register<double, NumberDriver>(builder, Kind.Number, "number", Properties.Number, 0);
        Register<Vector, VectorDriver>(builder, Kind.Vector2, "vector2", Properties.Vector2, default);
        Register<bool, BoolDriver>(builder, Kind.Bool, "bool", Properties.Boolean, false);
        Register<Color, ColorDriver>(builder, Kind.Color, "color", Properties.Color, Colors.White);
        Register<string, StringDriver>(builder, Kind.String, "string", Properties.Text, "");
        RegisterCondition<ResourceReference>(builder, Kind.Resource, "resource");
        builder.Driver<ImageSourceDriver>("value-image")
            .Catalog("指定图片", "输入", static () => new FluentIcon { Icon = FluentGlyph.Image, FontSize = 14 })
            .Output(ResourceType.Image).Activity(OnChange)
            .Field(ImageSourceDriver.File, static d => d.Source, static (d, v) => d.Source = v)
            .Runtime(static (driver, _) => new ImageSource(driver));
    }

    static void Register<T, TDriver>(PluginBuilder builder, Kind kind, string suffix, PropertyType<T> type, T initial)
        where TDriver : LiteralDriver<T>, new() {
        var mode = BlendOperations.ModeFor(kind);
        var value = new ModelField<T>("value", "值", type, initial,
            drivable: true,
            useSlotUnits: kind is Kind.Number or Kind.Vector2
                ? static d => ((TDriver)d).Mode is not ("multiply" or "divide" or "relativeMultiply")
                : null);
        builder.Driver<TDriver>("value-" + suffix)
            .Catalog("值", "输入", static () => new FluentIcon { Icon = FluentGlyph.NumberSymbol, FontSize = 14 }).Input(DriverInput.None).Output(kind).Activity(OnChange)
            .Field(mode, static d => d.Mode, static (d, v) => d.Mode = v)
            .Field(value, static d => d.Value, static (d, v) => d.Value = v)
            .Resolve(d => new(d.Mode == "override" ? DriverInput.None : kind, kind))
            .Summary(d => BlendOperations.FormatOperand(mode, d.Mode, ModelField<T>.Pack(d.Value)))
            .Runtime((_, _) => new Literal<T>(mode, value));

        BlendOperations.Register<T>(builder, kind, suffix);
        RegisterCondition<T>(builder, kind, suffix);
    }

    static void RegisterCondition<T>(PluginBuilder builder, Kind kind, string suffix) {
        builder.Driver<ConditionalDriver<T>>("if-" + suffix)
            .Catalog("条件分支", "容器", static () => new FluentIcon { Icon = FluentGlyph.BranchFork, FontSize = 14 }).Input(kind).Output(kind).Activity(OnChange)
            .Stack(new("condition", "条件", Kind.Bool, Kind.Bool, AlwaysEvaluate: true), static d => d.Condition)
            .Stack(new("then", "为真时", kind, kind), static d => d.Then)
            .Stack(new("else", "为假时", kind, kind), static d => d.Else)
            .Runtime(static (_, _) => new Conditional());
    }

    sealed class Literal<T>(ModelField<string> mode, ModelField<T> value) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return BlendOperations.Apply(context, context.Parameter(mode), ModelField<T>.Pack(context.Parameter(value)));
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
            var result = context.Input.AsVector() * context.Parameter(Factor);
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

    sealed class ImageSource(ImageSourceDriver driver) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return DriverValue.FromResource(ResourceType.Image, driver.Source);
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
