using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace Desuwa.CorePlugin.Sources;

[Driver("javascript", "JavaScript 数值", "处理")]
public sealed partial class JavaScriptDriver : Driver {
    static readonly PropertyType<string> CodeType = Properties.Text.WithMultiline().WithMonospace();

    [ModelProperty("code", "函数体 (input, t, dt, previous, amount)", Type = nameof(CodeType))]
    public partial string Code { get; set; } = "return input + amount * Math.sin(t * Math.PI * 2);";

    [ModelProperty("强度", Min = -10000, Max = 10000, Step = .1, Drivable = true)]
    public partial double Amount { get; set; } = 1;

    internal static void Register(PluginBuilder builder) =>
        builder.Driver<JavaScriptDriver>()
            .Input(DriverValueKind.Number).Output(DriverValueKind.Number)
            .Activity(PresentationActivity.Animated)
            .Runtime(static (driver, _) => new JavaScriptRuntime(driver,
                Environment.GetEnvironmentVariable("DESUWA_JS_DRIVER") == "1"));
}

// One interpreter per operation and surface. A document cannot grant itself permission.
internal sealed class JavaScriptRuntime(JavaScriptDriver driver, bool enabled) : IDriverRuntime {
    Engine? _engine;
    JsValue? _body;
    string? _source;
    string? _failure;
    double _seconds;

    public void PrepareFrame(TimeSpan elapsed, double dtSeconds) => _seconds = elapsed.TotalSeconds;

    public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
        needsMore = false;
        if (!enabled) {
            context.Warn("仅对可信场景启用 DESUWA_JS_DRIVER=1");
            return context.Input;
        }
        var code = driver.Code;
        if (_source != code) {
            Dispose();
            _source = code;
            _failure = null;
        }
        if (_failure == null) {
            try {
                if (_engine == null) Compile(code);
                var input = context.Input.AsNumber();
                var result = _engine!.Invoke(_body!, input, _seconds, context.DeltaSeconds,
                    context.Previous?.AsNumber() ?? input, context.Parameter(JavaScriptDriver.AmountField));
                if (result.IsNumber() && double.IsFinite(result.AsNumber())) {
                    needsMore = true;
                    return DriverValue.FromNumber(result.AsNumber());
                }
                _failure = "请返回有限数值";
            } catch (Exception ex) when (ex is not OutOfMemoryException) {
                var message = ex.Message;
                _failure = $"JavaScript · {ex.GetType().Name} · {message[..Math.Min(160, message.Length)]}";
            }
            // Avoid recompiling a broken script or repeatedly timing out on every frame.
            Dispose();
        }
        context.Warn(_failure);
        return context.Input;
    }

    void Compile(string code) {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 4096)
            throw new ArgumentException("请输入 1–4096 个字符的函数体");
        _engine = new Engine(options => {
            options.Strict().DisableStringCompilation().LimitRecursion(32).MaxStatements(2048)
                .LimitMemory(2 * 1024 * 1024).TimeoutInterval(TimeSpan.FromMilliseconds(20));
            options.Constraints.MaxArraySize = 4096;
            options.Constraints.StackOverflowGuard = true;
            options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(5);
            options.Json.MaxParseDepth = 32;
        });
        _body = _engine.Evaluate("(function(input, t, dt, previous, amount) {\n" + code + "\n})", "driver.js");
    }

    public void Dispose() {
        _body = null;
        _engine?.Dispose();
        _engine = null;
    }
}
