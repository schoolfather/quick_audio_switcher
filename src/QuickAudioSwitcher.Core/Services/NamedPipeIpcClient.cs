using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class NamedPipeIpcClient : INamedPipeIpcClient
    {
        private readonly string _pipeName;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public string PipeName => _pipeName;

        public NamedPipeIpcClient(string? pipeName = null)
        {
            _pipeName = pipeName ?? IpcConstants.GetUserScopedPipeName();
        }

        public async Task<IpcResponse> SendCommandAsync(
            IpcRequest request,
            TimeSpan timeout = default,
            CancellationToken cancellationToken = default)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            if (timeout == default || timeout.TotalMilliseconds <= 0)
                timeout = TimeSpan.FromMilliseconds(IpcConstants.DefaultClientTimeoutMs);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);

            try
            {
                using var clientStream = new NamedPipeClientStream(
                    ".",
                    _pipeName,
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous
                );

                await clientStream.ConnectAsync((int)timeout.TotalMilliseconds, cts.Token).ConfigureAwait(false);

                using var writer = new StreamWriter(clientStream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true)
                {
                    AutoFlush = true
                };
                using var reader = new StreamReader(clientStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

                string jsonRequest = JsonSerializer.Serialize(request, JsonOptions);
                await writer.WriteLineAsync(jsonRequest.AsMemory(), cts.Token).ConfigureAwait(false);
                await writer.FlushAsync(cts.Token).ConfigureAwait(false);

                string? jsonResponse = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(jsonResponse))
                {
                    return IpcResponse.Fail("Received empty response from running instance.", exitCode: 1);
                }

                var response = JsonSerializer.Deserialize<IpcResponse>(jsonResponse, JsonOptions);
                return response ?? IpcResponse.Fail("Failed to deserialize IPC response.", exitCode: 1);
            }
            catch (TimeoutException)
            {
                return IpcResponse.Fail($"Connection to Quick Audio Switcher timed out ({timeout.TotalMilliseconds}ms).", exitCode: 1);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return IpcResponse.Fail($"IPC communication timed out after {timeout.TotalMilliseconds}ms.", exitCode: 1);
            }
            catch (FileNotFoundException)
            {
                return IpcResponse.Fail("Quick Audio Switcher is not running or named pipe was not found.", exitCode: 1);
            }
            catch (UnauthorizedAccessException)
            {
                return IpcResponse.Fail("Access denied: Unable to connect to Quick Audio Switcher named pipe.", exitCode: 1);
            }
            catch (IOException ex)
            {
                return IpcResponse.Fail($"IPC I/O error: {ex.Message}", exitCode: 1);
            }
            catch (Exception ex)
            {
                return IpcResponse.Fail($"Unexpected IPC error: {ex.Message}", exitCode: 1);
            }
        }

        public IpcResponse SendCommand(IpcRequest request, TimeSpan timeout = default)
        {
            return SendCommandAsync(request, timeout).GetAwaiter().GetResult();
        }
    }
}
