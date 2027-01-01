using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace InkCanvas.Linkage.Sample;

internal sealed class OfficeJsAdapter(WebSocket socket) : ISource
{
    private const int Port = 43127;
    public string SourceId => "inkcanvas.sample.officejs";

    public static async Task RunAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.ListenLocalhost(Port, listener => listener.UseHttps()));
        await using var app = builder.Build();
        string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        int connected = 0;
        app.Use(async (context, next) =>
        {
            if (context.Request.Host.Value != $"localhost:{Port}" || !context.Request.IsHttps)
            {
                context.Response.StatusCode = 403;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        });
        app.UseWebSockets();
        var assets = Path.Combine(AppContext.BaseDirectory, "OfficeJs", "AddIn");
        app.MapGet("/taskpane.html", () => Results.File(Path.Combine(assets, "taskpane.html"), "text/html; charset=utf-8"));
        app.MapGet("/taskpane.js", () => Results.File(Path.Combine(assets, "taskpane.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/link", async context =>
        {
            if (!context.WebSockets.IsWebSocketRequest || context.Request.Headers.Origin != $"https://localhost:{Port}")
            {
                context.Response.StatusCode = 403;
                return;
            }
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            using var session = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, token);
            try
            {
                using var auth = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                auth.CancelAfter(5000);
                if (Encoding.UTF8.GetString(await ReceiveAsync(socket, auth.Token)) != code ||
                    Interlocked.CompareExchange(ref connected, 1, 0) != 0)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Pairing failed or busy", auth.Token);
                    return;
                }
                try
                {
                    Console.WriteLine("PowerPoint add-in paired.");
                    await PipeClient.RunAsync(new OfficeJsAdapter(socket), session.Token);
                }
                finally { Interlocked.Exchange(ref connected, 0); }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or InvalidDataException or JsonException)
            {
                Console.Error.WriteLine($"Office.js disconnected: {e.Message}");
            }
        });
        Console.WriteLine($"Add-in: {Path.Combine(assets, "manifest.xml")}\nPairing code: {code}");
        await app.StartAsync(token);
        await app.WaitForShutdownAsync(token);
    }

    private static async Task<byte[]> ReceiveAsync(WebSocket socket, CancellationToken token)
    {
        var bytes = new byte[8192];
        int length = 0;
        while (length < bytes.Length)
        {
            var part = await socket.ReceiveAsync(bytes.AsMemory(length), token);
            if (part.MessageType != WebSocketMessageType.Text) throw new WebSocketException("Expected a text frame");
            length += part.Count;
            if (part.EndOfMessage) return bytes[..length];
        }
        throw new WebSocketException("Office.js message too large");
    }

    private sealed record Response(bool Ok, bool IsPresenting, string? DocumentId, string? DocumentName,
        int? CurrentPage, int? TotalPages, bool ReportPage, bool ReportTotal, bool CanPage, bool CanJump);

    private async Task<Response> ExchangeAsync(object message, CancellationToken token)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
        await socket.SendAsync(data, WebSocketMessageType.Text, true, token);
        return JsonSerializer.Deserialize<Response>(await ReceiveAsync(socket, token), JsonSerializerOptions.Web)
            ?? throw new JsonException();
    }

    public async Task<Snapshot?> StatusAsync(CancellationToken token)
    {
        var r = await ExchangeAsync(new { command = "status" }, token);
        if (!r.Ok || !r.IsPresenting) return null;
        if (string.IsNullOrWhiteSpace(r.DocumentId) || r.CurrentPage is < 1 or > Protocol.MaxPage ||
            r.TotalPages is < 1 or > Protocol.MaxPage || r.CurrentPage > r.TotalPages)
            throw new InvalidDataException("Invalid Office.js state");
        return new Snapshot(r.DocumentId, r.DocumentName, true, r.CurrentPage, r.TotalPages, r.CanPage,
            r.CanJump, false, false, r.ReportPage, r.ReportTotal);
    }

    public async Task<bool> ExecuteAsync(Snapshot state, Message command, CancellationToken token) =>
        (await ExchangeAsync(new { state.DocumentId, command.Command, command.Page }, token)).Ok;
}
