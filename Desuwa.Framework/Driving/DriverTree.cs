using System.Collections.Immutable;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

public static class DriverTree {
    public const int MaxDepth = 16;
    public const int MaxNodes = 4096;

    public static IEnumerable<Driver> Walk(DriverStackCollection stacks, bool enabledOnly = false, PluginRegistry? registry = null) {
        foreach (var (_, stack) in stacks)
            foreach (var driver in Walk(stack.Operations, enabledOnly, registry))
                yield return driver;
    }

    public static IEnumerable<Driver> Walk(IEnumerable<Driver> drivers, bool enabledOnly = false, PluginRegistry? registry = null) {
        foreach (var driver in drivers) {
            if (enabledOnly && (!driver.IsEnabled || registry?.FindDriver(driver.SourceId)?.Bypass?.Invoke(driver) == true))
                continue;
            yield return driver;
            foreach (var (key, stack) in driver.Stacks) {
                if (enabledOnly && driver.GetFields().FirstOrDefault(p => p.Id == key)?.Active?.Invoke(driver) == false)
                    continue;
                foreach (var child in Walk(stack.Operations, enabledOnly, registry))
                    yield return child;
            }
        }
    }

    public static Driver Copy(Driver driver, PluginRegistry registry) => DriverCodec.Clone(driver, registry);

    public static ImmutableList<Driver> Copy(ImmutableList<Driver> drivers, PluginRegistry registry) =>
        drivers.ConvertAll(driver => Copy(driver, registry));

    public static void Copy(DriverStackCollection from, DriverStackCollection to, PluginRegistry registry) {
        var data = new System.Text.Json.Nodes.JsonObject();
        DriverCodec.WriteDrivers(data, from, registry);
        DriverCodec.ReadDrivers(data, to, registry, [], clone: true);
    }
}

public static class DriverSources {
    public const string Variable = "core:variable";
}

public static class DriverMath {
    public const double MaxAmount = 100_000;
    public static string KindLabel(DriverValueKind kind) => kind switch {
        DriverValueKind.Number => "数值",
        DriverValueKind.Vector2 => "向量",
        DriverValueKind.Bool => "布尔",
        DriverValueKind.Color => "颜色",
        DriverValueKind.String => "文本",
        DriverValueKind.Resource => "资源",
        _ => kind.ToString()
    };

    public static bool IsFiniteInRange(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;
}
