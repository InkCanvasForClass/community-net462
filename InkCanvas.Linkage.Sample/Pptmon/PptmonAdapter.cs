using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InkCanvas.Linkage.Sample;

internal sealed class PptmonAdapter : IPushSource, IDisposable
{
    public string SourceId => "inkcanvas.sample.pptmon";

    private readonly Stream pipe;
    private readonly StreamWriter writer;
    private readonly StreamReader reader;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task readLoop;
    private readonly Dictionary<string, TaskCompletionSource<Response?>> pending = new();
    private readonly object gate = new();
    private readonly SemaphoreSlim requestGate = new(1, 1);
    private TaskCompletionSource changed = NewSignal();
    private Snapshot? state;
    private int sequence;
    private bool watchSupported;
    private volatile bool dead;

    private PptmonAdapter(Stream pipe)
    {
        this.pipe = pipe;
        writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        reader = new StreamReader(pipe, Encoding.UTF8);
        readLoop = Task.Run(ReadLoopAsync);
    }

    public static async Task RunAsync(string name, CancellationToken token)
    {
        Console.WriteLine($"Waiting for Pptmon.Server on pipe '{name}'...");
        while (!token.IsCancellationRequested)
        {
            PptmonAdapter? adapter = null;
            try
            {
                adapter = await ConnectAsync(name, token);
                Console.WriteLine("Pptmon connected. Waiting for a presentation...");
                await PipeClient.RunAsync(adapter, token);
            }
            catch (TimeoutException) { }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException
                                      or UnauthorizedAccessException or OperationCanceledException && !token.IsCancellationRequested)
            {
                Console.Error.WriteLine($"Pptmon disconnected: {e.Message}");
            }
            finally { adapter?.Dispose(); }
            if (token.IsCancellationRequested) break;
            await Task.Delay(1000, token);
        }
    }

    internal static async Task<PptmonAdapter> ConnectAsync(string name, CancellationToken token)
    {
        var pipe = PipeClient.Open(name);
        await pipe.ConnectAsync(1000, token);
        var adapter = new PptmonAdapter(pipe);
        await adapter.InitializeAsync(token);
        return adapter;
    }

    private async Task InitializeAsync(CancellationToken token)
    {
        var ack = await RequestAsync("watch", null, null, token);
        if (ack == null) throw new IOException("Pptmon watch timed out");
        watchSupported = ack.Ok;
        if (!watchSupported) await RefreshAsync(token);
    }

    public Task<Snapshot?> StatusAsync(CancellationToken token)
    {
        if (dead) throw new SourceClosedException("Pptmon connection closed");
        return !watchSupported || state == null ? RefreshAsync(token) : Task.FromResult<Snapshot?>(state);
    }

    public async Task WaitForChangeAsync(Snapshot? current, CancellationToken token)
    {
        if (!watchSupported)
        {
            await Task.Delay(200, token);
            await RefreshAsync(token);
            return;
        }
        Task signal;
        Snapshot? snapshot;
        lock (gate)
        {
            if (dead) return;
            if (!Equals(state, current)) return;
            snapshot = state;
            signal = changed.Task;
        }
        if (snapshot != null)
        {
            await signal.WaitAsync(token);
            return;
        }
        // Pptmon does not emit an event when a presentation merely opens; poll while idle.
        var completed = await Task.WhenAny(signal, Task.Delay(200, token));
        if (completed != signal) await RefreshAsync(token);
    }

    public async Task<bool> ExecuteAsync(Snapshot current, Message command, CancellationToken token)
    {
        string op = command.Command switch
        {
            "next" => "next", "previous" => "prev", "goTo" => "goto",
            "startShow" => "start", "endShow" => "end", _ => throw new InvalidDataException()
        };
        try
        {
            var response = await RequestAsync(op, current.Target, op == "goto" ? command.Page : null, token);
            if (response is not { Ok: true }) return false;
            // Pptmon does not emit an event for its own start/end; refresh until it settles.
            if (watchSupported && op is "start" or "end") _ = RefreshAfterAsync(op == "start");
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task RefreshAfterAsync(bool presenting)
    {
        try
        {
            for (int i = 0; i < 4 && !dead; i++)
            {
                await Task.Delay(150, lifetime.Token);
                var next = await RefreshAsync(lifetime.Token);
                if (presenting ? next?.IsPresenting == true : next is not { IsPresenting: true }) return;
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
    }

    private async Task<Snapshot?> RefreshAsync(CancellationToken token)
    {
        await RequestAsync("status", null, null, token);
        return state;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private async Task<Response?> RequestAsync(string op, string? target, int? page, CancellationToken token)
    {
        if (dead) return null;
        string id = (++sequence).ToString();
        var completion = new TaskCompletionSource<Response?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate) pending[id] = completion;
        try
        {
            await requestGate.WaitAsync(token);
            try
            {
                var line = JsonSerializer.Serialize(new { id, op, target, page }, Json);
                await writer.WriteLineAsync(line);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(1500);
                return await completion.Task.WaitAsync(timeout.Token);
            }
            finally { requestGate.Release(); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException) { return null; }
        finally
        {
            lock (gate) pending.Remove(id);
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(lifetime.Token);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                var message = JsonSerializer.Deserialize<WireMessage>(line, Json);
                if (message == null) continue;
                if (message.State != null) Apply(message.State);
                if (message.Type == "event" || message.Id == null) continue;
                TaskCompletionSource<Response?>? completion;
                lock (gate) pending.TryGetValue(message.Id, out completion);
                completion?.TrySetResult(new Response(message.Id, message.Ok ?? false, message.State));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (JsonException) { }
        finally
        {
            dead = true;
            lock (gate)
            {
                foreach (var completion in pending.Values) completion.TrySetResult(null);
                pending.Clear();
                var signal = changed;
                changed = NewSignal();
                signal.TrySetResult();
            }
        }
    }

    private void Apply(Status status)
    {
        var next = Select(status.Sessions ?? Array.Empty<Session>());
        bool update;
        lock (gate)
        {
            update = !Equals(state, next);
            state = next;
            if (!update) return;
            var signal = changed;
            changed = NewSignal();
            signal.TrySetResult();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose()
    {
        lifetime.Cancel();
        pipe.Dispose();
    }

    private sealed record WireMessage(string? Type, string? Id, bool? Ok, Status? State);
    private sealed record Response(string Id, bool Ok, Status? State);
    private sealed record Status(Session[]? Sessions);
    internal sealed record Session(string Id, string? Name, string? FilePath, bool Attached, bool Dominant,
        bool Selected, bool Showing, bool EndScreen, int Page, int Count, Features? Capabilities);
    internal sealed record Features(Show? Slideshow);
    internal sealed record Show(bool Supported, bool Start, bool End, string? Paging, string? JumpTo);

    internal static Snapshot? Select(Session[] sessions)
    {
        var active = sessions.Where(s => s is { Attached: true } && !string.IsNullOrWhiteSpace(s.Id)).ToArray();
        var s = active.FirstOrDefault(s => s.Dominant && s.Showing)
            ?? active.FirstOrDefault(s => s.Selected && s.Showing)
            ?? active.FirstOrDefault(s => s.Showing)
            ?? active.FirstOrDefault(s => s.Selected)
            ?? (active.Length == 1 ? active[0] : null);
        if (s == null) return null;
        var show = s.Capabilities?.Slideshow;
        int? total = s.Count is > 0 and <= Protocol.MaxPage ? s.Count : null;
        int? page = s.Showing && !s.EndScreen && s.Page is > 0 and <= Protocol.MaxPage && !(s.Page > total) ? s.Page : null;
        string document = string.IsNullOrWhiteSpace(s.FilePath) ? "session:" + s.Id : s.FilePath;
        return new Snapshot(document, s.Name, s.Showing, page, total,
            CanPage: show is { Supported: true, Paging: "native" },
            CanJump: show is { Supported: true, JumpTo: "yes" },
            CanStart: show is { Supported: true, Start: true },
            CanEnd: show is { Supported: true, End: true }, Target: s.Id);
    }
}
