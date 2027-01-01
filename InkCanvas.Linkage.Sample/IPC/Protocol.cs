using System.Buffers.Binary;
using System.Text.Json;

namespace InkCanvas.Linkage.Sample;

internal interface ISource
{
    string SourceId { get; }
    Task<Snapshot?> StatusAsync(CancellationToken token);
    Task<bool> ExecuteAsync(Snapshot state, Message command, CancellationToken token);
}

internal interface IPushSource : ISource
{
    Task WaitForChangeAsync(Snapshot? current, CancellationToken token);
}

internal sealed class SourceClosedException(string message) : IOException(message);

internal sealed record Snapshot(string DocumentId, string? DocumentName, bool IsPresenting,
    int? CurrentPage, int? TotalPages, bool CanPage, bool CanJump, bool CanStart, bool CanEnd,
    bool ReportPage = true, bool ReportTotal = true, string? Target = null)
{
    public IEnumerable<string> Capabilities()
    {
        if (ReportPage) yield return "currentPage";
        if (ReportTotal) yield return "totalPages";
        if (CanPage) { yield return "previous"; yield return "next"; }
        if (CanJump) yield return "goTo";
        if (CanStart) yield return "startShow";
        if (CanEnd) yield return "endShow";
    }

    public string? Validate(Message request, string[] negotiated)
    {
        if (request.DocumentId != DocumentId) return "documentChanged";
        if (!negotiated.Contains(request.Command) || !Capabilities().Contains(request.Command)) return "notAvailable";
        return request.Command switch
        {
            "startShow" when !IsPresenting => null,
            "endShow" or "next" or "previous" when IsPresenting => null,
            "goTo" when IsPresenting => request.Page is null or < 1 or > Protocol.MaxPage || request.Page > TotalPages
                ? "outOfRange" : null,
            _ => "notAvailable"
        };
    }
}

internal sealed record Message(string Type, int? Version, string[]? Capabilities,
    string? RequestId, string? DocumentId, string? Command, int? Page);

internal static class Protocol
{
    public const int MaxPage = int.MaxValue - 2;
    public const int MaxBytes = 65536;

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > MaxBytes) throw new InvalidDataException("Invalid IPC frame length");
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web) ?? throw new JsonException();
    }

    public static async Task WriteAsync(Stream stream, object message, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
        if (body.Length > MaxBytes) throw new InvalidDataException("IPC frame too large");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
    }
}
