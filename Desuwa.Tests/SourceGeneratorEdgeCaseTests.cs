using System.Diagnostics;
using System.Runtime.CompilerServices;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Tests;

public sealed partial class SgUnclampedIntElement : Element {
    static readonly PropertyType<int> CustomIntRange = Properties.Integer.WithRange(5, 50);

    [ModelProperty("unclampedInt", "Unclamped Int", Clamp = false)]
    public partial int UnclampedInt { get; set; } = 0;

    [ModelProperty("customUnclampedInt", "Custom Unclamped Int", Type = nameof(CustomIntRange), Clamp = false)]
    public partial int CustomUnclampedInt { get; set; } = 10;

    [ModelProperty("defaultInt", "Default Int")]
    public partial int DefaultInt { get; set; } = 0;
}

public sealed class SourceGeneratorEdgeCaseTests {
    [Fact]
    public void IntProperty_ClampFalseWithoutMinMax_IsNotIgnored() {
        var unclamped = SgUnclampedIntElement.UnclampedIntField;
        Assert.NotNull(unclamped.Type.Hints.Number);
        Assert.False(unclamped.Type.Hints.Number!.Clamp);
        Assert.True(unclamped.Accepts(500_000));
        Assert.Equal(500_000, unclamped.Normalize(500_000));
        Assert.Equal(500_000, unclamped.Type.FromSignalBoxed(DriverValue.FromNumber(500_000)));

        var custom = SgUnclampedIntElement.CustomUnclampedIntField;
        Assert.NotNull(custom.Type.Hints.Number);
        Assert.Equal(5, custom.Type.Hints.Number!.Min);
        Assert.Equal(50, custom.Type.Hints.Number!.Max);
        Assert.False(custom.Type.Hints.Number!.Clamp);
        Assert.True(custom.Accepts(500));
        Assert.Equal(500, custom.Normalize(500));

        var control = SgUnclampedIntElement.DefaultIntField;
        Assert.True(control.Type.Hints.Number!.Clamp);
        Assert.False(control.Accepts(500_000));
    }

    [Fact]
    public void OwnedPropertyGenerator_ReportsDiagnostic_WhenDerivedTypeShadowsInheritedChildKey() {
        var repoRoot = FindRepoRoot();
        var frameworkCsproj = Path.Combine(repoRoot, "Desuwa.Framework", "Desuwa.Framework.csproj");
        var sgCsproj = Path.Combine(repoRoot, "Desuwa.SourceGenerators", "Desuwa.SourceGenerators.csproj");

        var tempRoot = Path.Combine(Path.GetTempPath(), "desuwa-sg-owned-dup-" + Guid.NewGuid().ToString("N"));
        var artifactsDir = Path.Combine(tempRoot, "artifacts");

        try {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(Path.Combine(tempRoot, "Probe.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <LangVersion>preview</LangVersion>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="{{frameworkCsproj}}" />
                    <ProjectReference Include="{{sgCsproj}}" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(Path.Combine(tempRoot, "Probe.cs"), """
                using Desuwa.Framework.Elements;
                using Desuwa.Framework.Plugins;

                namespace SgProbe;

                [Model("probe-child")]
                public sealed partial class ProbeChild : OwnedModel;

                public abstract partial class BaseOwner : Element {
                    [Owned]
                    public partial ProbeChild Primary { get; }
                }

                public sealed partial class DerivedOwnedShadow : BaseOwner {
                    [Owned("primary")]
                    public partial ProbeChild Shadowed { get; }
                }

                public sealed partial class DerivedCollectionShadow : BaseOwner {
                    [OwnedCollection("primary")]
                    public partial OwnedList<ProbeChild> ShadowedList { get; }
                }
                """);

            var psi = new ProcessStartInfo("dotnet",
                $"build \"{Path.Combine(tempRoot, "Probe.csproj")}\" --artifacts-path \"{artifactsDir}\" -m:1 --nologo -v minimal") {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            var output = stdout + "\n" + stderr;

            Assert.NotEqual(0, proc.ExitCode);
            Assert.Contains("DSW007", output);
            Assert.Contains("Shadowed", output);
            Assert.Contains("ShadowedList", output);
            Assert.Contains("inherited from a base class", output);
        } finally {
            try {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }
    }

    static string FindRepoRoot([CallerFilePath] string sourceFile = "") {
        var fromSource = Path.GetDirectoryName(sourceFile);
        if (!string.IsNullOrEmpty(fromSource)) {
            for (var dir = new DirectoryInfo(fromSource); dir != null; dir = dir.Parent) {
                if (File.Exists(Path.Combine(dir.FullName, "Desuwa.slnx")))
                    return dir.FullName;
            }
        }
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }) {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent) {
                if (File.Exists(Path.Combine(dir.FullName, "Desuwa.slnx")))
                    return dir.FullName;
            }
        }
        throw new DirectoryNotFoundException("Could not locate Desuwa.slnx.");
    }
}
