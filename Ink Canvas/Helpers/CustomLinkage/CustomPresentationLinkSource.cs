using InkCanvasLinkage.Core;
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Ink_Canvas.Helpers.CustomLinkage
{
    /// <summary>
    /// Presentation source for external apps over a local named pipe. The peer declares which
    /// state fields and commands it supports; unknown totals are allowed.
    /// </summary>
    internal sealed class CustomPresentationLinkSource : IPresentationLinkSource
    {
        private const int ProtocolVersion = 1;
        private const int MaxFrameBytes = 64 * 1024;
        private const int HandshakeTimeoutMs = 5000;
        private const int CommandTimeoutMs = 2000;
        private const int MaxPage = int.MaxValue - 2;

        private readonly object _sync = new object();
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private readonly PresentationLinkSession _session = new PresentationLinkSession();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pending =
            new ConcurrentDictionary<string, TaskCompletionSource<bool>>();
        private readonly Action<string, PresentationLogLevel> _logCallback;
        private readonly string _pipeName;
        private volatile PresentationLinkState _state = new PresentationLinkState(false, false, 0, 0);
        private HashSet<string> _negotiated = new HashSet<string>(StringComparer.Ordinal);
        private string _documentId;
        private NamedPipeServerStream _pipe;
        private CancellationTokenSource _serverCts;
        private Task _acceptTask;
        private int _connectionGeneration;
        private bool _monitoring;
        private bool _disposed;

        internal static string DefaultPipeName => $"InkCanvas.CustomLinkage.v{ProtocolVersion}.{Process.GetCurrentProcess().SessionId}";

        internal CustomPresentationLinkSource(Action<string, PresentationLogLevel> log) : this(log, DefaultPipeName) { }

        internal CustomPresentationLinkSource(Action<string, PresentationLogLevel> log, string pipeName)
        {
            _logCallback = log;
            _pipeName = pipeName;
            _session.StateChanged += state => { _state = state; StateChanged?.Invoke(state); };
            _session.PresentationOpen += state => PresentationOpen?.Invoke(state);
            _session.PresentationClose += state => PresentationClose?.Invoke(state);
            _session.SlideShowBegin += state => SlideShowBegin?.Invoke(state);
            _session.SlideShowNextSlide += state => SlideShowNextSlide?.Invoke(state);
            _session.SlideShowEnd += state => SlideShowEnd?.Invoke(state);
            _session.PPTConnectionChanged += value => PPTConnectionChanged?.Invoke(value);
            _session.SlideShowStateChanged += value => SlideShowStateChanged?.Invoke(value);
        }

        public event Action<PresentationLinkState> StateChanged;
        public event Action<PresentationLinkState> SlideShowBegin;
        public event Action<PresentationLinkState> SlideShowNextSlide;
        public event Action<PresentationLinkState> SlideShowEnd;
        public event Action<PresentationLinkState> PresentationOpen;
        public event Action<PresentationLinkState> PresentationClose;
        public event Action<bool> PPTConnectionChanged;
        public event Action<bool> SlideShowStateChanged;

        public PresentationLinkState State => _state;
        public PresentationCapabilities Capabilities { get; private set; }
        public bool IsSupportWPS { get; set; }
        public bool SkipAnimationsWhenNavigating { get; set; }
        public bool IsConnected => _state.IsConnected;
        public bool IsInSlideShow => _state.IsInSlideShow;
        public int SlidesCount => _state.TotalSlides;

        public void StartMonitoring()
        {
            lock (_sync)
            {
                if (_disposed || _monitoring) return;
                _monitoring = true;
                _connectionGeneration++;
                _serverCts = new CancellationTokenSource();
                var token = _serverCts.Token;
                _acceptTask = Task.Run(() => AcceptLoop(token));
            }
            Log("自定义联动源监听已启动", PresentationLogLevel.Event);
        }

        public void StopMonitoring(bool isShutdown = false)
        {
            lock (_sync)
            {
                if (!_monitoring) return;
                _monitoring = false;
                var cts = _serverCts;
                cts.Cancel();
                _ = _acceptTask.ContinueWith(_ => cts.Dispose(), TaskScheduler.Default);
                _serverCts = null;
                _acceptTask = null;
                Disconnect();
            }
            Log("自定义联动源监听已停止", PresentationLogLevel.Event);
        }

        public void ReloadConnection() => StartMonitoring();

        public PresentationMetadata GetPresentationMetadata() => _state.Presentation;
        public int GetCurrentSlideNumber() => _state.CurrentSlide;
        public string GetPresentationName() => _state.Presentation?.Name ?? string.Empty;

        public bool TryStartSlideShow() => Send("startShow", null);
        public bool TryEndSlideShow() => Send("endShow", null);
        public bool TryNavigateNext() => Send("next", null);
        public bool TryNavigatePrevious() => Send("previous", null);

        public bool TryNavigateToSlide(int slideNumber)
        {
            if (slideNumber <= 0 || slideNumber > MaxPage) return false;
            int total = _state.TotalSlides;
            if (total > 0 && slideNumber > total) return false;
            return Send("goTo", slideNumber);
        }

        public bool TryShowSlideNavigation() => false;
        public bool TryUnhideHiddenSlides() => false;
        public bool TryDisableAutoPlayTimings() => false;
        public bool SetEnhancedMonitoring(bool enabled, bool isShutdown = false) => false;
        public PresentationSmartRegions GetSmartRegions() => new PresentationSmartRegions();
        public IReadOnlyList<PresentationThumbnail> ExportSlideThumbnails(int width, int height) =>
            Array.Empty<PresentationThumbnail>();

        private bool Send(string command, int? page)
        {
            using var timeout = new CancellationTokenSource(CommandTimeoutMs);
            var token = timeout.Token;
            string requestId = Guid.NewGuid().ToString("N");
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            NamedPipeServerStream pipe;
            string documentId;
            lock (_sync)
            {
                pipe = _pipe;
                documentId = _documentId;
                if (pipe == null || documentId == null || !_negotiated.Contains(command)) return false;
                _pending[requestId] = completion;
            }
            var message = new CustomLinkMessage
            {
                Type = "command",
                RequestId = requestId,
                Command = command,
                Page = page,
                DocumentId = documentId
            };
            try
            {
                _writeGate.Wait(token);
                try
                {
                    // On .NET Framework the token alone cannot interrupt an in-flight pipe write.
                    using (token.Register(pipe.Dispose))
                        WriteMessageAsync(pipe, message, token).GetAwaiter().GetResult();
                }
                finally { _writeGate.Release(); }
                completion.Task.Wait(token);
                return completion.Task.Result;
            }
            catch (Exception ex)
            {
                Log($"发送联动命令 {command} 失败: {ex.Message}", PresentationLogLevel.Warning);
                return false;
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        private async Task AcceptLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                int generation = 0;
                try
                {
                    lock (_sync)
                    {
                        if (token.IsCancellationRequested) break;
                        generation = _connectionGeneration;
                        _pipe = pipe = CreateServerStream();
                    }
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    await HandleConnectionAsync(pipe, generation, token).ConfigureAwait(false);
                }
                catch (Exception) when (token.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    Log($"自定义联动源连接结束: {ex.Message}", PresentationLogLevel.Trace);
                }
                finally
                {
                    lock (_sync)
                    {
                        if (pipe != null && generation == _connectionGeneration) Disconnect();
                    }
                }
                if (!token.IsCancellationRequested)
                {
                    try { await Task.Delay(500, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task HandleConnectionAsync(NamedPipeServerStream pipe, int generation, CancellationToken token)
        {
            string sourceId;
            PresentationCapabilities flags;
            List<string> negotiated;
            CustomLinkMessage firstState;
            PresentationMetadata metadata;
            int page;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(HandshakeTimeoutMs);
                using (timeout.Token.Register(pipe.Dispose))
                {
                    var hello = await ReadMessageAsync(pipe, timeout.Token).ConfigureAwait(false);
                    if (hello?.Type != "hello" || hello.Version != ProtocolVersion || string.IsNullOrEmpty(hello.SourceId))
                    {
                        await WriteMessageAsync(pipe, new CustomLinkMessage
                        {
                            Type = "error", Error = "expected hello with version 1 and sourceId"
                        }, timeout.Token).ConfigureAwait(false);
                        return;
                    }

                    sourceId = hello.SourceId;
                    flags = CustomLinkCapability.ToFlags(hello.Capabilities);
                    negotiated = CustomLinkCapability.ToNames(flags);
                    await WriteMessageAsync(pipe, new CustomLinkMessage
                    {
                        Type = "helloAck", Version = ProtocolVersion, Capabilities = negotiated
                    }, timeout.Token).ConfigureAwait(false);

                    do { firstState = await ReadMessageAsync(pipe, timeout.Token).ConfigureAwait(false); }
                    while (!TryReadSnapshot(firstState, sourceId, flags, out metadata, out page));
                    timeout.CancelAfter(Timeout.Infinite);
                }
                timeout.Token.ThrowIfCancellationRequested();
            }

            lock (_sync)
            {
                if (generation != _connectionGeneration) return;
                _negotiated = new HashSet<string>(negotiated, StringComparer.Ordinal);
                Capabilities = flags;
                PublishSnapshot(firstState, metadata, page);
            }
            Log("自定义联动源已连接", PresentationLogLevel.Event);

            while (!token.IsCancellationRequested)
            {
                var message = await ReadMessageAsync(pipe, token).ConfigureAwait(false);
                lock (_sync)
                {
                    if (generation != _connectionGeneration) return;
                    if (message?.Type == "state")
                    {
                        if (TryReadSnapshot(message, sourceId, flags, out metadata, out page))
                            PublishSnapshot(message, metadata, page);
                    }
                    else if ((message?.Type == "result" || message?.Type == "error") && !string.IsNullOrEmpty(message.RequestId)
                        && _pending.TryRemove(message.RequestId, out var completion))
                    {
                        completion.TrySetResult(message.Type == "result" && message.Ok == true);
                    }
                }
            }
        }

        private bool TryReadSnapshot(CustomLinkMessage message, string sourceId, PresentationCapabilities flags,
            out PresentationMetadata metadata, out int page)
        {
            metadata = null;
            page = 0;
            if (message?.Type != "state") return false;
            if (message.IsPresenting == null)
            {
                Log("自定义联动状态缺少 isPresenting，已忽略", PresentationLogLevel.Warning);
                return false;
            }
            bool presenting = message.IsPresenting.Value;
            string documentId = string.IsNullOrEmpty(message.DocumentId) ? null : message.DocumentId;
            if (presenting && documentId == null)
            {
                Log("自定义联动状态正在放映但缺少 documentId，已忽略", PresentationLogLevel.Warning);
                return false;
            }
            if (documentId == null) return true;

            int total = 0;
            if (flags.HasFlag(PresentationCapabilities.CurrentPage) && message.CurrentPage.HasValue)
            {
                if (message.CurrentPage.Value < 1 || message.CurrentPage.Value > MaxPage)
                {
                    Log("自定义联动状态页码无效，已忽略", PresentationLogLevel.Warning);
                    return false;
                }
                page = message.CurrentPage.Value;
            }
            if (flags.HasFlag(PresentationCapabilities.TotalPages) && message.TotalPages.HasValue)
            {
                if (message.TotalPages.Value < 1 || message.TotalPages.Value > MaxPage)
                {
                    Log("自定义联动状态总页数无效，已忽略", PresentationLogLevel.Warning);
                    return false;
                }
                total = message.TotalPages.Value;
            }
            if (page > 0 && total > 0 && page > total)
            {
                Log("自定义联动状态页码超出总页数，已忽略", PresentationLogLevel.Warning);
                return false;
            }

            metadata = new PresentationMetadata(SafeName(message.DocumentName, documentId),
                DocumentKey(sourceId, documentId), total);
            return true;
        }

        private static string DocumentKey(string sourceId, string documentId)
        {
            // Keep unambiguous keys compatible with existing ZIPs. Encoded keys contain no slash after the scheme.
            if (sourceId.IndexOf('/') < 0 && documentId.IndexOf('/') < 0
                && sourceId.IndexOf('\r') < 0 && sourceId.IndexOf('\n') < 0
                && documentId.IndexOf('\r') < 0 && documentId.IndexOf('\n') < 0
                && documentId == documentId.Trim())
                return $"custom://{sourceId}/{documentId}";
            string Encode(string id) => Convert.ToBase64String(Encoding.UTF8.GetBytes(id)).Replace('/', '_');
            return $"custom://{Encode(sourceId)}.{Encode(documentId)}";
        }

        private void PublishSnapshot(CustomLinkMessage message, PresentationMetadata metadata, int page)
        {
            _documentId = metadata == null ? null : message.DocumentId;
            _session.Update(true, message.IsPresenting.Value, page, metadata, metadata?.FullName);
        }

        // Caller holds _sync so neither an old read nor a new listener can publish during teardown.
        private void Disconnect()
        {
            _connectionGeneration++;
            _pipe?.Dispose();
            _pipe = null;
            _negotiated.Clear();
            _documentId = null;
            Capabilities = PresentationCapabilities.None;
            foreach (var item in _pending)
                if (_pending.TryRemove(item.Key, out var completion))
                    completion.TrySetResult(false);
            _session.Update(false, false, 0, null);
        }

        private NamedPipeServerStream CreateServerStream()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var user = identity.User ?? throw new InvalidOperationException("The current Windows identity has no user SID.");
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
                return new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, MaxFrameBytes, MaxFrameBytes, security);
            }
        }

        private static async Task<CustomLinkMessage> ReadMessageAsync(Stream stream, CancellationToken token)
        {
            var header = new byte[4];
            await ReadExactAsync(stream, header, token).ConfigureAwait(false);
            int length = BitConverter.ToInt32(header, 0);
            if (length <= 0 || length > MaxFrameBytes)
                throw new InvalidDataException($"Invalid frame length {length}.");
            var body = new byte[length];
            await ReadExactAsync(stream, body, token).ConfigureAwait(false);
            return JsonConvert.DeserializeObject<CustomLinkMessage>(Encoding.UTF8.GetString(body));
        }

        private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer, offset, buffer.Length - offset, token).ConfigureAwait(false);
                if (read <= 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        private static Task WriteMessageAsync(Stream stream, CustomLinkMessage message, CancellationToken token)
        {
            var body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(message));
            if (body.Length > MaxFrameBytes) throw new InvalidDataException("Frame too large.");
            var frame = new byte[4 + body.Length];
            Buffer.BlockCopy(BitConverter.GetBytes(body.Length), 0, frame, 0, 4);
            Buffer.BlockCopy(body, 0, frame, 4, body.Length);
            return stream.WriteAsync(frame, 0, frame.Length, token);
        }

        private static string SafeName(string name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name)) name = fallback;
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (char.IsControl(chars[i])) chars[i] = ' ';
            string title = new string(chars).Trim();
            return title.Length == 0 ? fallback : title;
        }

        private void Log(string message, PresentationLogLevel level)
        {
            if (_logCallback != null) { _logCallback(message, level); return; }
            LogHelper.WriteLogToFile(message, level == PresentationLogLevel.Error ? LogHelper.LogType.Error
                : level == PresentationLogLevel.Warning ? LogHelper.LogType.Warning : LogHelper.LogType.Trace);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                StopMonitoring(true);
            }
        }
    }
}
