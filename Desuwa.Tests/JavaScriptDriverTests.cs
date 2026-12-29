using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Tests;

public class JavaScriptDriverTests {
    sealed class Invocation : IDriverInvocation {
        public string? Issue { get; set; }
        public DriverValue Parameter(string id) {
            Assert.Equal(JavaScriptDriver.AmountField.Id, id);
            return DriverValue.FromNumber(3);
        }
        public DriverValue EvaluateStack(string id, DriverValue input) => throw new NotSupportedException();
    }

    static double Run(JavaScriptRuntime runtime, JavaScriptDriver driver, Invocation invocation) {
        invocation.Issue = null;
        var context = new DriverSampleContext(invocation, driver, driver, DriverValue.FromNumber(5),
            DriverValue.FromNumber(2), .5, false, null, null);
        runtime.PrepareFrame(TimeSpan.FromSeconds(4), .5);
        var value = runtime.Sample(context, out var more);
        Assert.Equal(invocation.Issue == null, more);
        return value.AsNumber();
    }

    [Fact]
    public void RegisteredNumberTransformReceivesFrameAndDrivenAmount() {
        var registry = TestRegistry.CreateCore();
        var driver = registry.Create<JavaScriptDriver>();
        var entry = Assert.IsType<DriverRegistration>(registry[typeof(JavaScriptDriver)]);
        Assert.Equal(DriverValueKind.Number, entry.Input.Kind);
        Assert.Equal(DriverValueKind.Number, entry.OutputKind);
        driver.Code = "return input + t + dt + previous + amount;";
        var invocation = new Invocation();
        using var runtime = new JavaScriptRuntime(driver, true);
        for (int i = 0; i < 10; i++)
            Assert.Equal(14.5, Run(runtime, driver, invocation));
        using var disabled = new JavaScriptRuntime(driver, false);
        Assert.Equal(5, Run(disabled, driver, invocation));
        Assert.NotNull(invocation.Issue);
    }

    [Theory]
    [InlineData("return (")]
    [InlineData("return Infinity;")]
    [InlineData("return '42';")]
    [InlineData("while (true) {}")]
    [InlineData("return eval('42');")]
    [InlineData("return System.Environment;")]
    public void ErrorsBypassUntilEdited(string code) {
        var driver = new JavaScriptDriver { Code = code };
        var invocation = new Invocation();
        using var runtime = new JavaScriptRuntime(driver, true);
        Assert.Equal(5, Run(runtime, driver, invocation));
        Assert.NotNull(invocation.Issue);
        Assert.Equal(5, Run(runtime, driver, invocation));
        driver.Code = "return input * 2;";
        Assert.Equal(10, Run(runtime, driver, invocation));
        Assert.Null(invocation.Issue);
    }
}
