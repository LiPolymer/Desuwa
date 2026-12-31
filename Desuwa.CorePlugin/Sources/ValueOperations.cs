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

[Driver("group", "编组", "容器")]
public sealed class GroupDriver : Driver {
    public DriverStack Content { get; } = new();
}

[Driver("vector2-split", "拆轴", "容器")]
public sealed class SplitDriver : Driver {
    public DriverStack X { get; } = new();
    public DriverStack Y { get; } = new();
}

[Driver("vector2-scale", "数乘", "处理")]
public sealed partial class ScaleDriver : Driver {
    [ModelProperty("因子", Drivable = true)]
    public partial double Factor { get; set; } = 1;
}

[Driver("vector2-rotate", "旋转向量", "处理")]
public sealed partial class VectorRotateDriver : Driver {
    static readonly PropertyType<double> AngleType = Properties.Angle.WithRange(-180, 180, clamp: false)
        .WithStep(5, largeStep: 15, dragStep: .5).WithFormat("0.##");

    [ModelProperty("角度（正值顺时针）", Type = nameof(AngleType), Drivable = true)]
    public partial double Angle { get; set; } = 90;
}

[Driver("vector2-swap-xy", "交换 X / Y", "处理")]
public sealed class VectorSwapXYDriver : Driver { }

public abstract partial class LiteralDriver<T>(T initial) : OperandDriver {
    [ObservableProperty] public partial T Value { get; set; } = initial;
}

public sealed class NumberDriver() : LiteralDriver<double>(0) { }
public sealed class VectorDriver() : LiteralDriver<Vector>(default) { }
public sealed class BoolDriver() : LiteralDriver<bool>(false) { }
public sealed class ColorDriver() : LiteralDriver<Color>(Colors.White) { }
public sealed class StringDriver() : LiteralDriver<string>("") { }

[Driver("value-image", "指定图片", "输入")]
public sealed partial class ImageSourceDriver : Driver {
    static readonly PropertyType<FileReference?> FileType = Properties.File(MediaFiles.ImageSlot);

    [ModelProperty("图片", Type = nameof(FileType))]
    public partial FileReference? Source { get; set; }
}

public sealed class ConditionalDriver<T> : Driver {
    public DriverStack Condition { get; } = new();
    public DriverStack Then { get; } = new();
    public DriverStack Else { get; } = new();
}

internal static class ValueOperations {
    internal static void Register(PluginBuilder builder) {
        builder.Driver<GroupDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Layer, FontSize = 14 }).Input(DriverInput.Any).Output(Kind.Number).Activity(OnChange)
            .Stack(new("content", "内容", Kind.Number, Kind.Number, AllowRangeWrapping: true,
                CanUnwrap: static d => d.IsEnabled && ((GroupDriver)d).Content.Operations.Count > 0, AlwaysEvaluate: true),
                static d => d.Content)
            .Transparent("content")
            .Runtime(static (_, _) => new Group());
        builder.Driver<SplitDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.BranchFork, FontSize = 14 }).Input(Kind.Vector2).Output(Kind.Vector2).Activity(OnChange)
            .Stack(new("x", "X", Kind.Number, Kind.Number, AlwaysEvaluate: true), static d => d.X)
            .Stack(new("y", "Y", Kind.Number, Kind.Number, AlwaysEvaluate: true), static d => d.Y)
            .Runtime(static (_, _) => new Split());
        builder.Driver<ScaleDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.NumberSymbol, FontSize = 14 }).Input(Kind.Vector2).Output(Kind.Vector2).Activity(OnChange)
            .Summary(static d => $"×{FromNumber(d.Factor)}")
            .Runtime(static (_, _) => new Scale());
        builder.Driver<VectorRotateDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.ArrowRotateClockwise, FontSize = 14 }).Input(Kind.Vector2).Output(Kind.Vector2).Activity(OnChange)
            .AuthoringHelp("将输入向量绕原点旋转，angle 为可驱动的角度（度）。屏幕坐标中正值顺时针，+90° 将 (x, y) 变为 (-y, x)。")
            .Summary(static d => $"{FromNumber(d.Angle)}°")
            .Runtime(static (_, _) => new Rotate());
        builder.Driver<VectorSwapXYDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.ArrowSwap, FontSize = 14 }).Input(Kind.Vector2).Output(Kind.Vector2).Activity(OnChange)
            .AuthoringHelp("只交换两个分量，(x, y) 变为 (y, x)，保留各自的符号。可用于变换的 rotationXY，让水平输入控制绕 Y 轴旋转，垂直输入控制绕 X 轴旋转。")
            .Summary(static _ => "(X, Y) → (Y, X)")
            .Runtime(static (_, _) => new SwapXY());
        Register<double, NumberDriver>(builder, Kind.Number, "number", Properties.Number, 0);
        Register<Vector, VectorDriver>(builder, Kind.Vector2, "vector2", Properties.Vector2, default);
        Register<bool, BoolDriver>(builder, Kind.Bool, "bool", Properties.Boolean, false);
        Register<Color, ColorDriver>(builder, Kind.Color, "color", Properties.Color, Colors.White);
        Register<string, StringDriver>(builder, Kind.String, "string", Properties.Text, "");
        RegisterCondition<ResourceReference>(builder, Kind.Resource, "resource");
        builder.Driver<ImageSourceDriver>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Image, FontSize = 14 })
            .Output(MediaFiles.Image).Activity(OnChange)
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
            var result = context.Input.AsVector() * context.Parameter(ScaleDriver.FactorField);
            if (double.IsFinite(result.X) && double.IsFinite(result.Y)) return FromVector(result);
            context.Warn("计算结果溢出，已跳过");
            return context.Input;
        }

        public void Dispose() { }
    }

    sealed class Rotate : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var v = context.Input.AsVector();
            var (sin, cos) = double.SinCosPi((context.Parameter(VectorRotateDriver.AngleField) % 360) / 180);
            var result = new Vector(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
            if (double.IsFinite(result.X) && double.IsFinite(result.Y)) return FromVector(result);
            context.Warn("计算结果溢出，已跳过");
            return context.Input;
        }

        public void Dispose() { }
    }

    sealed class SwapXY : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var v = context.Input.AsVector();
            return FromVector(new(v.Y, v.X));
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
            return DriverValue.FromResource(MediaFiles.Image, driver.Source);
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
