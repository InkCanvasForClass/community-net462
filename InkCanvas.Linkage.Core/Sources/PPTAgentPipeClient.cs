using InkCanvasPPTAgent.Contracts;
#if NETFRAMEWORK
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PipePayload = Newtonsoft.Json.Linq.JToken;
#else
using System.Text.Json;
using PipePayload = System.Text.Json.JsonElement;
#endif
using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace InkCanvasLinkage.Core.Sources
{
    internal sealed class PPTAgentPipeClient : IDisposable
    {
        private readonly object _sendLock = new object();
#if !NETFRAMEWORK
        private static readonly JsonSerializerOptions PayloadJsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };
#endif

        private readonly ConcurrentDictionary<string, TaskCompletionSource<PipePayload>> _pendingRequests = new ConcurrentDictionary<string, TaskCompletionSource<PipePayload>>();

        private CancellationTokenSource _cts;
        private NamedPipeClientStream _pipe;
        private Task _connectLoopTask;
        private volatile bool _isConnected;
        private bool _disposed;
        private readonly LogHelper LogHelper;
        public PPTAgentPipeClient(LogHelper log) { LogHelper = log; }

        public event Action<bool> ConnectionChanged;
        public event Action<PPTState> StateReceived;
        public event Action<string, PPTState> EventReceived;

        public bool IsConnected => _isConnected && _pipe?.IsConnected == true;

        public void Start()
        {
            if (_disposed) return;
            if (_cts != null) return;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _connectLoopTask = Task.Run(() => ConnectLoop(token));
        }

        public void Stop()
        {
            try
            {
                CancellationTokenSource cts;
                lock (_sendLock)
                {
                    cts = _cts;
                    _cts = null;
                    cts?.Cancel();
                    ClosePipe();
                    FailPendingRequests(new IOException("PPT Agent pipe stopped."));
                }
                if (cts != null)
                {
                    if (_connectLoopTask == null) cts.Dispose();
                    else _ = _connectLoopTask.ContinueWith(_ => cts.Dispose());
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"停止 PPT Agent Pipe 客户端失败: {ex}", LogHelper.LogType.Warning);
            }
        }

        public bool SendCommand(string command, object data = null)
        {
            var message = new PPTPipeMessage<object>
            {
                Type = PPTMessageTypes.Command,
                Cmd = command,
                Data = data,
                RequestId = Guid.NewGuid().ToString("N")
            };

            return TrySendMessage(message);
        }

        public T SendRequest<T>(string command, object data = null, int timeoutMilliseconds = PipeConstants.RequestTimeoutMilliseconds)
        {
            var requestId = Guid.NewGuid().ToString("N");
#if NET45
            var tcs = new TaskCompletionSource<PipePayload>();
#else
            var tcs = new TaskCompletionSource<PipePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
#endif
            _pendingRequests[requestId] = tcs;

            var message = new PPTPipeMessage<object>
            {
                Type = PPTMessageTypes.Command,
                Cmd = command,
                Data = data,
                RequestId = requestId
            };

            if (!TrySendMessage(message))
            {
                _pendingRequests.TryRemove(requestId, out _);
                return default;
            }

            try
            {
                if (!tcs.Task.Wait(timeoutMilliseconds))
                {
                    _pendingRequests.TryRemove(requestId, out _);
                    LogHelper.WriteLogToFile($"PPT Agent 命令超时: {command}", LogHelper.LogType.Warning);
                    return default;
                }

                return DeserializePayload<T>(tcs.Task.Result);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"PPT Agent 请求失败 [{command}]: {ex}", LogHelper.LogType.Warning);
                return default;
            }
            finally
            {
                _pendingRequests.TryRemove(requestId, out _);
            }
        }

        private async Task ConnectLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeClientStream pipe = null;
                try
                {
                    pipe = new NamedPipeClientStream(".", PipeConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
#if NET45
                    // The connection loop already runs on a worker thread.
                    pipe.Connect(PipeConstants.ConnectTimeoutMilliseconds);
#else
                    await pipe.ConnectAsync(PipeConstants.ConnectTimeoutMilliseconds, token).ConfigureAwait(false);
#endif

                    lock (_sendLock)
                    {
                        if (token.IsCancellationRequested) break;
                        _pipe = pipe;
                        SetConnected(true);
                    }
                    SendCommand(PPTCommands.State);

                    Listen(pipe, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (TimeoutException)
                {
                    pipe?.Dispose();
                }
                catch (IOException)
                {
                    pipe?.Dispose();
                }
                catch (Exception ex)
                {
                    pipe?.Dispose();
                    LogHelper.WriteLogToFile($"PPT Agent Pipe 连接循环异常: {ex.Message}", LogHelper.LogType.Trace);
                }
                finally
                {
                    lock (_sendLock)
                    {
                        if (ReferenceEquals(_pipe, pipe))
                        {
                            _pipe = null;
                            SetConnected(false);
                            FailPendingRequests(new IOException("PPT Agent pipe disconnected."));
                        }
                    }
                    pipe?.Dispose();
                }

                if (!token.IsCancellationRequested)
                {
                    try { await Task.Delay(1000, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private void Listen(NamedPipeClientStream pipe, CancellationToken token)
        {
            while (!token.IsCancellationRequested && pipe.IsConnected)
            {
                var json = PipeFrame.ReadFrame(pipe);
                DispatchMessage(json);
            }
        }

        private void DispatchMessage(string json)
        {
            try
            {
#if NETFRAMEWORK
                var obj = JObject.Parse(json);
                var type = obj.Value<string>(nameof(PPTPipeMessage<object>.Type));
                var command = obj.Value<string>(nameof(PPTPipeMessage<object>.Cmd));
                var requestId = obj.Value<string>(nameof(PPTPipeMessage<object>.RequestId));
                var data = obj[nameof(PPTPipeMessage<object>.Data)];
#else
                var message = JsonSerializer.Deserialize<PPTPipeMessage<PipePayload>>(json)
                    ?? throw new JsonException("Expected a PPT Agent pipe message object.");
                var type = message.Type;
                var command = message.Cmd;
                var requestId = message.RequestId;
                var data = message.Data;
#endif

                if ((type == PPTMessageTypes.Response || type == PPTMessageTypes.Error) && !string.IsNullOrEmpty(requestId))
                {
                    if (_pendingRequests.TryRemove(requestId, out var tcs))
                    {
                        if (type == PPTMessageTypes.Error)
                        {
#if NETFRAMEWORK
                            var error = obj.Value<string>(nameof(PPTPipeMessage<object>.Error));
#else
                            var error = message.Error;
#endif
                            tcs.TrySetException(new InvalidOperationException(error ?? "PPT Agent command failed."));
                        }
                        else
                        {
                            tcs.TrySetResult(data);
                        }
                    }
                    return;
                }

                if (type == PPTMessageTypes.State)
                {
                    var state = DeserializePayload<PPTState>(data);
                    if (state != null)
                        StateReceived?.Invoke(state);
                    return;
                }

                if (type == PPTMessageTypes.Event)
                {
                    var state = DeserializePayload<PPTState>(data);
                    EventReceived?.Invoke(command, state);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"解析 PPT Agent Pipe 消息失败: {ex}", LogHelper.LogType.Warning);
            }
        }

        private static T DeserializePayload<T>(PipePayload data)
        {
#if NETFRAMEWORK
            return data == null || data.Type == JTokenType.Null ? default : data.ToObject<T>();
#else
            if (data.ValueKind == JsonValueKind.Undefined || data.ValueKind == JsonValueKind.Null)
                return default;

#if NET5_0
            return JsonSerializer.Deserialize<T>(data.GetRawText(), PayloadJsonOptions);
#else
            return data.Deserialize<T>(PayloadJsonOptions);
#endif
#endif
        }

        private bool TrySendMessage<T>(PPTPipeMessage<T> message)
        {
            try
            {
                var pipe = _pipe;
                if (pipe == null || !pipe.IsConnected)
                    return false;

#if NETFRAMEWORK
                var json = JsonConvert.SerializeObject(message);
#else
                var json = JsonSerializer.Serialize(message);
#endif
                lock (_sendLock)
                {
                    if (pipe == null || !pipe.IsConnected)
                        return false;
                    PipeFrame.WriteFrame(pipe, json);
                }
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"发送 PPT Agent Pipe 消息失败: {ex.Message}", LogHelper.LogType.Warning);
                ClosePipe();
                return false;
            }
        }

        private void SetConnected(bool connected)
        {
            if (_isConnected == connected) return;
            _isConnected = connected;
            ConnectionChanged?.Invoke(connected);
        }

        private void ClosePipe()
        {
            try { _pipe?.Dispose(); } catch { }
            _pipe = null;
            SetConnected(false);
        }

        private void FailPendingRequests(Exception ex)
        {
            foreach (var item in _pendingRequests)
            {
                if (_pendingRequests.TryRemove(item.Key, out var tcs))
                    tcs.TrySetException(ex);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _cts?.Dispose();
        }
    }
}
