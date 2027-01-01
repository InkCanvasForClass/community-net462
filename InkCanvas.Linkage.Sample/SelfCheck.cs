using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace InkCanvas.Linkage.Sample;

internal static class SelfCheck
{
    private sealed class Source : ISource
    {
        public string SourceId => "sample.check";
        public Snapshot? Current { get; set; } = new("deck", "联动测试", true, 1, 3, true, true, false, false);
        public int Calls { get; private set; }
        public Task<Snapshot?> StatusAsync(CancellationToken token) => Task.FromResult(Current);
        public Task<bool> ExecuteAsync(Snapshot state, Message command, CancellationToken token)
        {
            Calls++;
            Current = state with { CurrentPage = command.Page };
            return Task.FromResult(true);
        }
    }

    public static async Task RunAsync()
    {
        static void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException(label);
        }

        var idle = new PptmonAdapter.Session("1", "demo", null, true, false, true, false, false, 1, 3, null);
        var show = idle with { Id = "2", Showing = true, Selected = false, FilePath = "demo.pptx",
            Capabilities = new(new(true, true, true, "native", "yes")) };
        Check(PptmonAdapter.Select([]) == null, "empty session list");
        Check(PptmonAdapter.Select([idle]) is { CurrentPage: null, CanPage: false }, "idle session");
        Check(PptmonAdapter.Select([idle, show]) is { Target: "2", DocumentId: "demo.pptx", CanPage: true,
            CanJump: true, CanEnd: true, CurrentPage: 1 }, "show selection");
        Check(PptmonAdapter.Select([show with { EndScreen = true }])?.CurrentPage == null, "end screen");

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = stop.Token;
        string name = "Linkage.Sample.Check." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var source = new Source();
        var client = PipeClient.RunAsync(source, token, name);
        await server.WaitForConnectionAsync(token);
        var hello = await Read("hello");
        Check(hello.GetProperty("sourceId").GetString() == source.SourceId && hello.GetProperty("version").GetInt32() == 1,
            "hello fields");
        await Protocol.WriteAsync(server, new { type = "helloAck", version = 1, capabilities = new[] { "currentPage", "goTo" } }, token);
        var initial = await Read("state");
        Check(initial.GetProperty("documentName").GetString() == "联动测试" &&
            !initial.TryGetProperty("totalPages", out _), "UTF-8 and negotiated fields");
        await Command("old", "goTo", 2, "documentChanged");
        await Command("deck", "goTo", 4, "outOfRange");
        await Command("deck", "next", null, "notAvailable");
        await Command("deck", "goTo", 3, null);
        Check(source.Calls == 1, "invalid commands forwarded");
        source.Current = null;
        Check(!(await Read("state")).GetProperty("isPresenting").GetBoolean(), "release on source loss");
        server.Disconnect();
        source.Current = new("second", null, true, null, 3, false, false, false, false, ReportPage: false);
        await server.WaitForConnectionAsync(token);
        var capabilities = (await Read("hello")).GetProperty("capabilities");
        Check(capabilities.GetArrayLength() == 1 && capabilities[0].GetString() == "totalPages", "reconnect capabilities");
        await Protocol.WriteAsync(server, new { type = "helloAck", version = 1, capabilities }, token);
        Check(!(await Read("state")).TryGetProperty("currentPage", out _), "unknown page not advertised");

        string pptName = "Linkage.Sample.Pptmon." + Guid.NewGuid().ToString("N");
        using var pptServer = new NamedPipeServerStream(pptName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var serving = ServePptmonAsync(pptServer, token);
        using var adapter = await PptmonAdapter.ConnectAsync(pptName, token);
        var pptInitial = await adapter.StatusAsync(token);
        Check(pptInitial is { IsPresenting: false, CurrentPage: null, TotalPages: 3 }, "pptmon initial state");
        Check(await adapter.ExecuteAsync(pptInitial!, new Message("command", null, null, "r1", pptInitial!.DocumentId, "startShow", null), token),
            "pptmon start command");
        await adapter.WaitForChangeAsync(pptInitial, token);
        var shown = await adapter.StatusAsync(token);
        Check(shown is { IsPresenting: true, CurrentPage: 1 }, "pptmon push event");
        Check(await adapter.ExecuteAsync(shown!, new Message("command", null, null, "r2", shown!.DocumentId, "goTo", 3), token),
            "pptmon goTo command");
        Check((await adapter.StatusAsync(token)) is { CurrentPage: 3 }, "pptmon command state");
        Check(!await adapter.ExecuteAsync(shown!, new Message("command", null, null, "r3", shown!.DocumentId, "next", null), token),
            "pptmon command timeout");
        var afterTimeout = await adapter.StatusAsync(token);
        Check(afterTimeout is { CurrentPage: 3 } && await adapter.ExecuteAsync(afterTimeout,
            new Message("command", null, null, "r4", afterTimeout!.DocumentId, "goTo", 2), token), "pptmon survives timeout");
        adapter.Dispose();
        pptServer.Dispose();
        await stop.CancelAsync();
        try { await serving; } catch (IOException) { } catch (ObjectDisposedException) { } catch (OperationCanceledException) { }
        try { await client; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

        Console.WriteLine("Sample self-checks passed.");

        async Task<JsonElement> Read(string type)
        {
            var frame = await Protocol.ReadAsync<JsonElement>(server, token);
            Check(frame.GetProperty("type").GetString() == type, type);
            return frame;
        }

        async Task Command(string documentId, string command, int? page, string? error)
        {
            string requestId = Guid.NewGuid().ToString("N");
            await Protocol.WriteAsync(server, new { type = "command", requestId, documentId, command, page }, token);
            var result = await Read("result");
            Check(result.GetProperty("requestId").GetString() == requestId && result.GetProperty("ok").GetBoolean() == (error == null)
                && result.GetProperty("error").GetString() == error, command);
            Check((await Read("state")).GetProperty("currentPage").GetInt32() == (error == null ? page : 1), "state after command");
        }
    }

    private static async Task ServePptmonAsync(NamedPipeServerStream server, CancellationToken token)
    {
        await server.WaitForConnectionAsync(token);
        using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
        using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        bool showing = false;
        bool stallNext = true;
        int page = 0;
        object State() => new
        {
            sessions = new[]
            {
                new
                {
                    id = "session:mock", name = "mock.pptx", filePath = @"C:\mock.pptx",
                    attached = true, dominant = true, selected = true, showing, endScreen = false, page, count = 3,
                    capabilities = new { slideshow = new { supported = true, start = true, end = true, paging = "native", jumpTo = "yes" } }
                }
            }
        };
        void Send(object message) { writer.WriteLine(JsonSerializer.Serialize(message, json)); }
        while (!token.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(token);
            if (line == null) break;
            var request = JsonSerializer.Deserialize<JsonElement>(line);
            string id = request.GetProperty("id").GetString()!;
            string op = request.GetProperty("op").GetString()!;
            switch (op)
            {
                case "watch":
                case "status":
                    Send(new { id, ok = true, state = State() });
                    break;
                case "start":
                    Send(new { id, ok = true, state = State() });
                    await Task.Delay(50, token);
                    showing = true;
                    page = 1;
                    Send(new { type = "event", @event = "began", state = State() });
                    break;
                case "goto":
                    page = request.GetProperty("page").GetInt32();
                    Send(new { id, ok = true, state = State() });
                    Send(new { type = "event", @event = "changed", state = State() });
                    break;
                case "next" when stallNext:
                    stallNext = false;
                    break;
                default:
                    Send(new { id, ok = false, state = State() });
                    break;
            }
        }
    }
}
