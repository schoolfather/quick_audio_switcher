using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class NamedPipeIpcServer : INamedPipeIpcServer
    {
        private readonly string _pipeName;
        private Func<IpcRequest, Task<IpcResponse>>? _handler;
        private CancellationTokenSource? _cts;
        private Task? _listenerTask;
        private readonly object _stateLock = new();
        private bool _isDisposed;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public bool IsRunning
        {
            get
            {
                lock (_stateLock)
                {
                    return _listenerTask != null && !_listenerTask.IsCompleted && _cts != null && !_cts.IsCancellationRequested;
                }
            }
        }

        public string PipeName => _pipeName;

        public NamedPipeIpcServer(string? pipeName = null)
        {
            _pipeName = pipeName ?? IpcConstants.GetUserScopedPipeName();
        }

        public void Start(Func<IpcRequest, Task<IpcResponse>> handler)
        {
            lock (_stateLock)
            {
                if (_isDisposed)
                    throw new ObjectDisposedException(nameof(NamedPipeIpcServer));

                if (IsRunning)
                    return;

                _handler = handler ?? throw new ArgumentNullException(nameof(handler));
                _cts = new CancellationTokenSource();
                _listenerTask = Task.Run(() => ListenLoopAsync(_cts.Token));
            }
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream? serverStream = null;
                try
                {
                    serverStream = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                    );

                    await serverStream.WaitForConnectionAsync(token).ConfigureAwait(false);

                    // Hand off to background worker immediately so we can accept subsequent clients
                    _ = HandleClientConnectionAsync(serverStream, token);
                }
                catch (OperationCanceledException)
                {
                    serverStream?.Dispose();
                    break;
                }
                catch (ObjectDisposedException)
                {
                    serverStream?.Dispose();
                    break;
                }
                catch (Exception)
                {
                    serverStream?.Dispose();
                    if (token.IsCancellationRequested)
                        break;

                    try
                    {
                        await Task.Delay(50, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        private async Task HandleClientConnectionAsync(NamedPipeServerStream stream, CancellationToken token)
        {
            using (stream)
            {
                try
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true)
                    {
                        AutoFlush = true
                    };

                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    readCts.CancelAfter(TimeSpan.FromSeconds(5));

                    var sb = new StringBuilder(256);
                    var charBuf = new char[1024];
                    bool exceeded = false;
                    int discarded = 0;
                    const int maxDiscard = 256 * 1024;
                    while (true)
                    {
                        int read = await reader.ReadAsync(charBuf.AsMemory(0, charBuf.Length), readCts.Token).ConfigureAwait(false);
                        if (read <= 0) break;
                        int nl = Array.IndexOf(charBuf, '\n', 0, read);
                        if (!exceeded)
                        {
                            int toAppend = nl >= 0 ? nl : read;
                            if (sb.Length + toAppend > 4096)
                            {
                                exceeded = true;
                                discarded += read;
                            }
                            else
                            {
                                sb.Append(charBuf, 0, toAppend);
                            }
                        }
                        else
                        {
                            discarded += read;
                            if (discarded > maxDiscard)
                            {
                                // Drop runaway stream without allocating RAM
                                return;
                            }
                        }
                        if (nl >= 0) break;
                    }

                    if (exceeded)
                    {
                        var errResp = IpcResponse.Fail("Payload exceeds maximum allowable message size of 4096 bytes.");
                        string errJson = JsonSerializer.Serialize(errResp, JsonOptions);
                        await writer.WriteLineAsync(errJson.AsMemory(), token).ConfigureAwait(false);
                        await writer.FlushAsync(token).ConfigureAwait(false);
                        return;
                    }

                    string line = sb.ToString().TrimEnd('\r');
                    if (string.IsNullOrWhiteSpace(line))
                        return;

                    IpcRequest? request;
                    try
                    {
                        request = JsonSerializer.Deserialize<IpcRequest>(line, JsonOptions);
                    }
                    catch (Exception ex)
                    {
                        var errResp = IpcResponse.Fail($"Invalid JSON IPC payload: {ex.Message}");
                        string errJson = JsonSerializer.Serialize(errResp, JsonOptions);
                        await writer.WriteLineAsync(errJson.AsMemory(), token).ConfigureAwait(false);
                        await writer.FlushAsync(token).ConfigureAwait(false);
                        return;
                    }

                    IpcResponse response;
                    if (request == null)
                    {
                        response = IpcResponse.Fail("Empty or null IPC request received.");
                    }
                    else if (_handler != null)
                    {
                        var sw = Stopwatch.StartNew();
                        try
                        {
                            response = await _handler(request).ConfigureAwait(false);
                            if (response.ExecutionDurationMs <= 0)
                            {
                                response.ExecutionDurationMs = sw.ElapsedMilliseconds;
                            }
                        }
                        catch (Exception ex)
                        {
                            response = IpcResponse.Fail($"Handler error: {ex.Message}", durationMs: sw.ElapsedMilliseconds);
                        }
                    }
                    else
                    {
                        response = IpcResponse.Fail("No IPC request handler registered on server.");
                    }

                    string responseLine = JsonSerializer.Serialize(response, JsonOptions);
                    await writer.WriteLineAsync(responseLine.AsMemory(), token).ConfigureAwait(false);
                    await writer.FlushAsync(token).ConfigureAwait(false);

                    try
                    {
                        stream.WaitForPipeDrain();
                    }
                    catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
                }
                catch (Exception)
                {
                    // Pipe connection broken or client aborted connection
                }
            }
        }

        public void Stop()
        {
            lock (_stateLock)
            {
                if (_cts != null && !_cts.IsCancellationRequested)
                {
                    _cts.Cancel();
                }
            }

            try
            {
                _listenerTask?.Wait(500);
            }
            catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }

            lock (_stateLock)
            {
                _cts?.Dispose();
                _cts = null;
                _listenerTask = null;
            }
        }

        public void Dispose()
        {
            lock (_stateLock)
            {
                if (_isDisposed)
                    return;

                _isDisposed = true;
            }

            Stop();
            GC.SuppressFinalize(this);
        }
    }
}
