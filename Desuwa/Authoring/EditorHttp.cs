using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Desuwa.Services;

internal static class EditorHttp {
    const int Port = 17321;
    static readonly string Authority = $"127.0.0.1:{Port}";
    static readonly string Origin = "http://" + Authority;
    internal static readonly string Endpoint = Origin + "/mcp";

    internal static async Task Serve(IEnumerable<McpServerTool> tools, Action started, Action<string> disconnected,
        CancellationToken token) {
        // Never inherit URLs, Kestrel endpoints or appsettings from the desktop working directory.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseKestrelCore().UseSockets().ConfigureKestrel(options => {
            options.Listen(IPAddress.Loopback, Port);
            options.Limits.MaxRequestBodySize = 1024 * 1024;
            options.Limits.MaxConcurrentConnections = 32;
        });
        builder.Services.AddRouting();
        builder.Services.AddMcpServer(options => {
            options.ServerInfo = new Implementation { Name = "Desuwa.Editor", Version = "0.2.0" };
            options.ServerInstructions = "Call editor.attach first. Confirm the pairing code with the user before accessing the live wallpaper.";
        }).WithHttpTransport(options => {
            options.Stateless = false;
            options.MaxIdleSessionCount = 16;
        }).WithTools(tools);

        await using var app = builder.Build();
        app.Use(async (context, next) => {
            var request = context.Request;
            if (request.Host.Value != Authority ||
                request.Headers.TryGetValue("Origin", out var origin) && (origin.Count != 1 || origin[0] != Origin)) {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
            if (HttpMethods.IsDelete(request.Method) && context.Response.StatusCode is >= 200 and < 300 &&
                request.Headers.TryGetValue("Mcp-Session-Id", out var id) && id.Count == 1)
                disconnected(id.ToString());
        });
        app.MapMcp("/mcp");
        await app.StartAsync(token);
        try {
            started();
            await Task.Delay(Timeout.Infinite, token);
        } finally {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await app.StopAsync(timeout.Token);
        }
    }
}
