using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace InkCanvas.Linkage.Sample;

internal static class PipeClient
{
    private static readonly string PipeName = $"InkCanvas.CustomLinkage.v1.{Process.GetCurrentProcess().SessionId}";

    public static NamedPipeClientStream Open(string name) => new(".", name, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);

    public static async Task RunAsync(ISource source, CancellationToken token, string? pipeName = null)
    {
        bool waiting = false;
        while (!token.IsCancellationRequested)
        {
            var state = await PollAsync(source, token);
            if (state == null)
            {
                await Task.Delay(300, token);
                continue;
            }

            using var pipe = Open(pipeName ?? PipeName);
            try
            {
                await pipe.ConnectAsync(500, token);
                waiting = false;
                await SessionAsync(pipe, source, state, token);
            }
            catch (TimeoutException)
            {
                if (!waiting) Console.WriteLine("Waiting for ICC custom linkage...");
                waiting = true;
            }
            catch (Exception e) when (e is not SourceClosedException && (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException))
            {
                pipe.Dispose();
                Console.Error.WriteLine($"ICC disconnected: {e.Message}");
                await Task.Delay(500, token);
            }
        }
    }

    private static async Task<Snapshot?> PollAsync(ISource source, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(1000);
        return await source.StatusAsync(timeout.Token);
    }

    private static async Task SessionAsync(Stream pipe, ISource source, Snapshot state, CancellationToken token)
    {
        string[] offered = state.Capabilities().ToArray();
        string[] negotiated;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(4500);
            await Protocol.WriteAsync(pipe, new { type = "hello", version = 1, source.SourceId, capabilities = offered }, timeout.Token);
            var ack = await Protocol.ReadAsync<Message>(pipe, timeout.Token);
            if (ack is not { Type: "helloAck", Version: 1, Capabilities: not null })
                throw new InvalidDataException("Expected helloAck v1");
            negotiated = offered.Intersect(ack.Capabilities).ToArray();
            await PublishAsync(state, timeout.Token);
        }
        Console.WriteLine($"ICC connected: {source.SourceId} ({string.Join(", ", negotiated)})");

        // Keep a single pending read across polls, including partially received frames.
        bool push = source is IPushSource;
        var read = Protocol.ReadAsync<Message>(pipe, token);
        while (!token.IsCancellationRequested)
        {
            if (push) await Task.WhenAny(read, ((IPushSource)source).WaitForChangeAsync(state, token));
            else await Task.WhenAny(read, Task.Delay(200, token));
            var current = await source.StatusAsync(token);
            bool command = read.IsCompleted;
            if (command)
            {
                var request = await read;
                if (request.Type != "command" || string.IsNullOrWhiteSpace(request.RequestId))
                    throw new InvalidDataException("Expected command with requestId");
                string? error = current == null || current.Target != state.Target || current.DocumentId != state.DocumentId
                    ? "documentChanged"
                    : current.Validate(request, negotiated);
                if (error == null)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(1500);
                    try
                    {
                        if (!await source.ExecuteAsync(current!, request, deadline.Token)) error = "notAvailable";
                    }
                    catch (OperationCanceledException)
                    {
                        error = "notAvailable";
                    }
                }
                await ReplyAsync(request, error);
                if (error == null) current = push ? await source.StatusAsync(token) : await PollAsync(source, token);
            }
            if (current == null || !offered.SequenceEqual(current.Capabilities()))
            {
                await Protocol.WriteAsync(pipe, new { type = "state", documentId = (string?)null, isPresenting = false }, token);
                return;
            }
            if (command || current != state) await PublishAsync(current, token);
            state = current;
            if (command) read = Protocol.ReadAsync<Message>(pipe, token);
        }

        Task ReplyAsync(Message request, string? error) => Protocol.WriteAsync(pipe,
            new { type = "result", request.RequestId, ok = error == null, error }, token);

        Task PublishAsync(Snapshot s, CancellationToken ct)
        {
            var body = new Dictionary<string, object?>
            {
                ["type"] = "state", ["documentId"] = s.DocumentId,
                ["documentName"] = s.DocumentName, ["isPresenting"] = s.IsPresenting
            };
            if (negotiated.Contains("currentPage")) body["currentPage"] = s.CurrentPage;
            if (negotiated.Contains("totalPages")) body["totalPages"] = s.TotalPages;
            return Protocol.WriteAsync(pipe, body, ct);
        }
    }
}
