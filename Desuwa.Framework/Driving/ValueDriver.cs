using System.Collections.Immutable;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

public sealed record ValueDriver(string Target, string SourceId) {
    public Guid Id { get; init; } = Guid.NewGuid();
    public bool Enabled { get; init; } = true;
    public string? Name { get; init; }
    public Guid? VariableId { get; init; }
    public ImmutableDictionary<string, DriverValue> Parameters { get; init; } = ImmutableDictionary<string, DriverValue>.Empty;
    public ImmutableDictionary<string, ImmutableList<ValueDriver>> Stacks { get; init; } = ImmutableDictionary<string, ImmutableList<ValueDriver>>.Empty;
    public ImmutableList<ValueDriver> Stack(string id) => Stacks.GetValueOrDefault(id) ?? [];
    public ValueDriver WithStack(string id, ImmutableList<ValueDriver> items) =>
        this with { Stacks = items.Count == 0 ? Stacks.Remove(id) : Stacks.SetItem(id, items) };
    public DriverValue Parameter(DriverParameter parameter) =>
        Parameters.TryGetValue(parameter.Id, out var value) && parameter.Accepts(value) ? value : parameter.Default;
}

public static class DriverTree {
    public const int MaxDepth = 16;
    public const int MaxNodes = 4096;

    public static IEnumerable<ValueDriver> Walk(IEnumerable<ValueDriver> drivers, bool enabledOnly = false, PluginRegistry? registry = null) {
        foreach (var driver in drivers) {
            var descriptor = enabledOnly ? registry?.FindDriverSource(driver.SourceId) : null;
            if (enabledOnly && (!driver.Enabled || descriptor?.Bypass?.Invoke(driver) == true))
                continue;
            yield return driver;
            foreach (var (key, stack) in driver.Stacks) {
                if (key.StartsWith('$') && descriptor != null &&
                    descriptor.Parameters.FirstOrDefault(p => p.StackId == key)?.Visible?.Invoke(driver) == false)
                    continue;
                foreach (var child in Walk(stack, enabledOnly, registry))
                    yield return child;
            }
        }
    }

    public static ImmutableList<ValueDriver> Copy(ImmutableList<ValueDriver> drivers) =>
        drivers.ConvertAll(static d => Copy(d, d.Target));

    public static ValueDriver Copy(ValueDriver driver, string target) => driver with {
        Id = Guid.NewGuid(), Target = target,
        Stacks = driver.Stacks.Count == 0 ? driver.Stacks : driver.Stacks.ToImmutableDictionary(
            pair => pair.Key, pair => pair.Value.ConvertAll(child => Copy(child, target)))
    };
}

public interface IDrivable {
    ImmutableList<ValueDriver> Drivers { get; set; }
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
        _ => kind.ToString()
    };

    public static bool IsFiniteInRange(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;
}
