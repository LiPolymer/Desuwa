using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Desuwa.Services;
using FluentAvalonia.Styling;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Desuwa.Mcp;

internal static class Program {
    [STAThread]
    static int Main(string[] args) {
        if (args.Length is not (2 or 4) || args[0] != "--workspace" || args.Length == 4 && args[2] != "--plugins") {
            Console.Error.WriteLine("Desuwa.Mcp --workspace <dedicated directory> [--plugins <trusted directory>]");
            return 2;
        }
        // Reserve the original stdout stream for the protocol, including during plugin startup.
        var transport = new StdioServerTransport("Desuwa.Mcp");
        Console.SetOut(Console.Error);
        var options = new McpServerOptions {
            ServerInfo = new Implementation { Name = "Desuwa.Mcp", Version = "0.2.0" },
            ToolCollection = new()
        };
        var builder = AppBuilder.Configure<Application>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
        if (OperatingSystem.IsLinux()) builder.With(new Avalonia.Media.FontManagerOptions {
            DefaultFamilyName = "DejaVu Sans",
            FontFamilyMappings = new Dictionary<string, Avalonia.Media.FontFamily>() { ["Segoe UI"] = "DejaVu Sans", ["Consolas"] = "DejaVu Sans Mono" }
        });
        builder.SetupWithoutStarting();
        Application.Current!.Styles.Add(new FluentAvaloniaTheme());
        var directory = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
        using var lease = File.Open(Path.Combine(directory, ".authoring.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var workspace = new Workspace(directory, AuthoringPlugins.Load(directory, args.Length == 4 ? args[3] : null));
        new Tools(workspace).Register(options);
        using var done = new CancellationTokenSource();
        var run = Task.Run(async () => {
            try {
                await using var server = McpServer.Create(transport, options);
                await server.RunAsync();
            } finally {
                done.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        run.GetAwaiter().GetResult();
        return 0;
    }
}
