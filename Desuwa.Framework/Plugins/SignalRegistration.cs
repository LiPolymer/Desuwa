using System.Collections.Immutable;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Plugins;

/// <summary>One named output of a signal block, produced by a qualified native driver registration.</summary>
public sealed record SignalOutput(string Key, string Label, string DriverId);

/// <summary>Factory metadata only. Each instantiated port has its own persistent identity and demand.</summary>
public sealed record SignalRegistration(string Id, string Label, ImmutableArray<SignalOutput> Outputs) {
    internal SignalNode Create(PluginRegistry registry, Guid? host = null) {
        var outputs = Outputs.Select(p => CreateOutput(registry.Drivers[p.DriverId], p.Label)).ToImmutableArray();
        return new(Guid.NewGuid(), Label, outputs, host);
    }

    internal static SceneVariable CreateOutput(DriverRegistration entry, string label) {
        var driver = entry.Create();
        var kind = entry.Signature(driver).Output;
        var output = new SceneVariable { Name = label, Kind = kind };
        if (kind == DriverValueKind.Resource)
            output.Value = DriverValue.FromResource(entry.OutputConstraint ?? throw new InvalidOperationException("缺少资源约束"), null);
        output.Drivers.For(SceneVariable.ValueTarget).Operations = [driver];
        return output;
    }
}
