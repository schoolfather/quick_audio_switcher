using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Core.Network
{
    public interface ILocalApiServer : IDisposable, IAsyncDisposable
    {
        bool IsRunning { get; }
        int Port { get; }
        string Token { get; }
        int ConnectedClientsCount { get; }
        Task StartAsync(CancellationToken cancellationToken = default);
        Task StopAsync(CancellationToken cancellationToken = default);
        Task BroadcastAsync(ApiEventMessage message, CancellationToken cancellationToken = default);
    }

    public class LocalApiServer : ILocalApiServer
    {
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        private readonly AppSettings? _settings;
        private readonly IAudioDeviceService? _deviceService;
        private readonly IAudioSessionService? _sessionService;
        private readonly IChatMixEngine? _chatMixEngine;
        private readonly IProfileManager? _profileManager;
        private readonly ILicenseService? _licenseService;

        private readonly ConcurrentDictionary<WebSocketClientSession, byte> _activeSessions = new();
        private readonly object _stateLock = new();

        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _listenTask;
        private DateTime _startTimeUtc = DateTime.UtcNow;

        public bool IsRunning { get; private set; }
        public int Port { get; }
        public string Token { get; }
        public int ConnectedClientsCount => _activeSessions.Count;

        private string CurrentToken => _settings?.LocalApiToken ?? Token;

        private static string GenerateSecureToken()
        {
            byte[] bytes = new byte[32];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        public LocalApiServer(
            AppSettings settings,
            IAudioDeviceService? deviceService = null,
            IAudioSessionService? sessionService = null,
            IChatMixEngine? chatMixEngine = null,
            IProfileManager? profileManager = null,
            ILicenseService? licenseService = null)
            : this(settings.LocalApiPort, settings.LocalApiToken ?? "", deviceService, sessionService, chatMixEngine, profileManager, licenseService)
        {
            _settings = settings;
            if (string.IsNullOrWhiteSpace(_settings.LocalApiToken))
            {
                _settings.LocalApiToken = Token;
            }
        }

        public LocalApiServer(
            IAudioDeviceService? deviceService = null,
            IAudioSessionService? sessionService = null,
            IChatMixEngine? chatMixEngine = null,
            IProfileManager? profileManager = null,
            ILicenseService? licenseService = null)
            : this(49152, GenerateSecureToken(), deviceService, sessionService, chatMixEngine, profileManager, licenseService)
        {
        }

        public LocalApiServer(
            int port,
            string token,
            IAudioDeviceService? deviceService = null,
            IAudioSessionService? sessionService = null,
            IChatMixEngine? chatMixEngine = null,
            IProfileManager? profileManager = null,
            ILicenseService? licenseService = null)
        {
            Port = port > 0 ? port : 49152;
            Token = string.IsNullOrWhiteSpace(token) ? GenerateSecureToken() : token.Trim();
            _deviceService = deviceService;
            _sessionService = sessionService;
            _chatMixEngine = chatMixEngine;
            _profileManager = profileManager;
            _licenseService = licenseService;
        }

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            lock (_stateLock)
            {
                if (IsRunning) return Task.CompletedTask;

                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
                _listener.Start();

                IsRunning = true;
                _startTimeUtc = DateTime.UtcNow;
                _cts = new CancellationTokenSource();
            }

            SubscribeEvents();
            DiagnosticLogger.Instance.LogInfo($"[LocalApi] Server started on http://127.0.0.1:{Port}/");

            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token), CancellationToken.None);
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            HttpListener? listener;
            CancellationTokenSource? cts;
            Task? listenTask;

            lock (_stateLock)
            {
                if (!IsRunning) return;
                IsRunning = false;

                listener = _listener;
                _listener = null;
                cts = _cts;
                _cts = null;
                listenTask = _listenTask;
                _listenTask = null;
            }

            UnsubscribeEvents();

            try
            {
                cts?.Cancel();
            }
            catch { }

            try
            {
                listener?.Stop();
                listener?.Close();
            }
            catch { }

            if (listenTask != null)
            {
                try
                {
                    await Task.WhenAny(listenTask, Task.Delay(1000, cancellationToken)).ConfigureAwait(false);
                }
                catch { }
            }

            foreach (var session in _activeSessions.Keys)
            {
                try
                {
                    if (session.IsOpen)
                    {
                        await session.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server stopping", CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch { }
                session.Dispose();
            }
            _activeSessions.Clear();

            cts?.Dispose();
            DiagnosticLogger.Instance.LogInfo("[LocalApi] Server stopped.");
        }

        public async Task BroadcastAsync(ApiEventMessage message, CancellationToken cancellationToken = default)
        {
            if (_activeSessions.IsEmpty) return;

            var json = JsonSerializer.Serialize(message, _jsonOptions);
            var bytes = Encoding.UTF8.GetBytes(json);
            var segment = new ArraySegment<byte>(bytes);

            var deadSessions = new List<WebSocketClientSession>();
            foreach (var session in _activeSessions.Keys)
            {
                if (session.IsOpen)
                {
                    try
                    {
                        await session.SendAsync(segment, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        deadSessions.Add(session);
                    }
                }
                else
                {
                    deadSessions.Add(session);
                }
            }

            foreach (var dead in deadSessions)
            {
                _activeSessions.TryRemove(dead, out _);
                dead.Dispose();
            }
        }

        private async Task ListenLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
            {
                try
                {
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => HandleRequestAsync(context, ct), ct);
                }
                catch (HttpListenerException) when (ct.IsCancellationRequested || _listener == null || !_listener.IsListening)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    DiagnosticLogger.Instance.LogError($"[LocalApi] Error in accept loop: {ex.Message}", ex);
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken ct)
        {
            var request = context.Request;
            var response = context.Response;

            try
            {
                var path = request.Url?.AbsolutePath?.TrimEnd('/') ?? "";
                if (string.IsNullOrEmpty(path)) path = "/";

                // WebSocket endpoint: /ws
                if (request.IsWebSocketRequest && path.Equals("/ws", StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsAuthorized(request, allowQueryToken: true))
                    {
                        response.Headers.Add("WWW-Authenticate", "Bearer realm=\"QuickAudioSwitcher\"");
                        await SendJsonResponseAsync(response, 401, new { error = "Unauthorized. Bearer token required." }).ConfigureAwait(false);
                        return;
                    }

                    HttpListenerWebSocketContext wsContext;
                    try
                    {
                        wsContext = await context.AcceptWebSocketAsync(subProtocol: null).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogError($"[LocalApi] WebSocket upgrade failed: {ex.Message}", ex);
                        response.StatusCode = 500;
                        response.Close();
                        return;
                    }

                    var session = new WebSocketClientSession(wsContext.WebSocket);
                    _ = HandleWebSocketClientAsync(session, ct);
                    return;
                }

                // Auth check for all REST endpoints (Authorization: Bearer <token> header only)
                if (!IsAuthorized(request, allowQueryToken: false))
                {
                    response.Headers.Add("WWW-Authenticate", "Bearer realm=\"QuickAudioSwitcher\"");
                    await SendJsonResponseAsync(response, 401, new { error = "Unauthorized. Bearer token required." }).ConfigureAwait(false);
                    return;
                }

                var method = request.HttpMethod.ToUpperInvariant();

                switch (method, path.ToLowerInvariant())
                {
                    case ("GET", "/api/v1/status"):
                        await HandleGetStatusAsync(response).ConfigureAwait(false);
                        break;

                    case ("GET", "/api/v1/devices"):
                        await HandleGetDevicesAsync(response).ConfigureAwait(false);
                        break;

                    case ("POST", "/api/v1/devices/switch"):
                        await HandleDeviceSwitchAsync(request, response).ConfigureAwait(false);
                        break;

                    case ("POST", "/api/v1/devices/toggle-mute"):
                        await HandleDeviceToggleMuteAsync(request, response).ConfigureAwait(false);
                        break;

                    case ("GET", "/api/v1/sessions"):
                        await HandleGetSessionsAsync(response).ConfigureAwait(false);
                        break;

                    case ("POST", "/api/v1/sessions/volume"):
                        await HandleSessionVolumeAsync(request, response).ConfigureAwait(false);
                        break;

                    case ("GET", "/api/v1/chatmix"):
                        await HandleGetChatMixAsync(response).ConfigureAwait(false);
                        break;

                    case ("POST", "/api/v1/chatmix"):
                        await HandlePostChatMixAsync(request, response).ConfigureAwait(false);
                        break;

                    case ("POST", "/api/v1/profiles/apply"):
                        await HandleProfileApplyAsync(request, response).ConfigureAwait(false);
                        break;

                    default:
                        await SendJsonResponseAsync(response, 404, new { error = $"Endpoint '{request.HttpMethod} {path}' not found." }).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[LocalApi] Request error: {ex.Message}", ex);
                try
                {
                    await SendJsonResponseAsync(response, 500, new { error = "Internal server error: " + ex.Message }).ConfigureAwait(false);
                }
                catch { }
            }
            finally
            {
                if (!request.IsWebSocketRequest)
                {
                    try { response.Close(); } catch { }
                }
            }
        }

        private bool IsAuthorized(HttpListenerRequest request, bool allowQueryToken = false)
        {
            var expectedToken = CurrentToken;
            if (string.IsNullOrWhiteSpace(expectedToken)) return false;

            var authHeader = request.Headers["Authorization"];
            if (!string.IsNullOrWhiteSpace(authHeader))
            {
                var trimmed = authHeader.Trim();
                if (trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    var token = trimmed["Bearer ".Length..].Trim();
                    if (!string.IsNullOrEmpty(token) && ConstantTimeEquals(token, expectedToken))
                    {
                        return true;
                    }
                }
            }

            if (allowQueryToken)
            {
                var queryToken = request.QueryString["token"];
                if (!string.IsNullOrWhiteSpace(queryToken) && ConstantTimeEquals(queryToken.Trim(), expectedToken))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ConstantTimeEquals(string provided, string expected)
        {
            byte[] providedBytes = Encoding.UTF8.GetBytes(provided);
            byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
            return CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
        }

        private async Task HandleGetStatusAsync(HttpListenerResponse response)
        {
            var status = new ApiStatusDto
            {
                Status = "running",
                Version = AppInfo.Version,
                IsPro = _licenseService?.IsPro ?? true,
                LicenseStatus = _licenseService?.CurrentStatus.ToString() ?? "ProLifetime",
                ActiveProfileId = _profileManager?.ActiveProfile?.Id,
                ActiveProfileName = _profileManager?.ActiveProfile?.Name,
                DevicesCount = _deviceService?.GetActiveDevices(EDataFlow.eAll).Count ?? 0,
                SessionsCount = _sessionService?.GetActiveSessions().Count ?? 0,
                ChatMixBalance = _chatMixEngine?.Balance,
                UptimeSeconds = Math.Round((DateTime.UtcNow - _startTimeUtc).TotalSeconds, 2)
            };
            await SendJsonResponseAsync(response, 200, status).ConfigureAwait(false);
        }

        private async Task HandleGetDevicesAsync(HttpListenerResponse response)
        {
            var devices = _deviceService?.GetActiveDevices(EDataFlow.eAll) ?? Array.Empty<AudioDeviceInfo>();
            var dtos = devices.Select(d => new ApiDeviceDto
            {
                Id = d.Id,
                Name = d.Name,
                DisplayName = d.DisplayName,
                DataFlow = d.DataFlow == EDataFlow.eCapture ? "capture" : "render",
                IsDefaultMultimedia = d.IsDefaultConsole,
                IsDefaultCommunications = d.IsDefaultCommunications,
                MasterVolume = d.MasterVolume,
                VolumePercent = (int)Math.Round(d.MasterVolume * 100),
                IsMuted = d.IsMuted,
                CustomAlias = d.CustomAlias,
                IsBluetooth = d.IsBluetooth,
                BatteryLevelPercent = d.BatteryLevelPercent
            }).ToList();
            await SendJsonResponseAsync(response, 200, dtos).ConfigureAwait(false);
        }

        private async Task HandleDeviceSwitchAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            var req = await ReadJsonBodyAsync<DeviceSwitchRequest>(request).ConfigureAwait(false);
            if (req == null || string.IsNullOrWhiteSpace(req.DeviceId))
            {
                await SendJsonResponseAsync(response, 400, new DeviceSwitchResponse { Success = false, Message = "deviceId is required" }).ConfigureAwait(false);
                return;
            }
            if (_deviceService == null)
            {
                await SendJsonResponseAsync(response, 503, new DeviceSwitchResponse { Success = false, DeviceId = req.DeviceId, Message = "AudioDeviceService not available" }).ConfigureAwait(false);
                return;
            }

            try
            {
                var role = req.Role?.ToLowerInvariant() ?? "all";
                var captureDevices = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                bool isInput = captureDevices.Any(d => string.Equals(d.Id, req.DeviceId, StringComparison.OrdinalIgnoreCase));

                if (isInput)
                {
                    DeviceSwitch.SetInput(_deviceService, req.DeviceId);
                }
                else
                {
                    bool linkComms = role != "multimedia" && role != "media" && role != "console" && role != "game";
                    DeviceSwitch.SetOutput(_deviceService, req.DeviceId, linkCommunications: linkComms);
                }

                await SendJsonResponseAsync(response, 200, new DeviceSwitchResponse
                {
                    Success = true,
                    DeviceId = req.DeviceId,
                    Role = role,
                    Message = "Device switched successfully"
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendJsonResponseAsync(response, 400, new DeviceSwitchResponse
                {
                    Success = false,
                    DeviceId = req.DeviceId,
                    Role = req.Role,
                    Message = ex.Message
                }).ConfigureAwait(false);
            }
        }

        private async Task HandleDeviceToggleMuteAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            var req = await ReadJsonBodyAsync<DeviceToggleMuteRequest>(request).ConfigureAwait(false);
            if (_deviceService == null)
            {
                await SendJsonResponseAsync(response, 503, new DeviceToggleMuteResponse { Success = false }).ConfigureAwait(false);
                return;
            }

            try
            {
                bool isMuted = false;
                string targetDeviceId = req?.DeviceId ?? "";

                if (!string.IsNullOrWhiteSpace(targetDeviceId))
                {
                    isMuted = _deviceService.ToggleMasterMute(targetDeviceId);
                }
                else if (string.Equals(req?.DataFlow, "capture", StringComparison.OrdinalIgnoreCase))
                {
                    isMuted = _deviceService.ToggleDefaultMicMute();
                    var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                           ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
                    if (mic != null) targetDeviceId = mic.Id;
                }
                else
                {
                    var dev = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                           ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
                    if (dev != null)
                    {
                        targetDeviceId = dev.Id;
                        isMuted = _deviceService.ToggleMasterMute(dev.Id);
                    }
                }

                await SendJsonResponseAsync(response, 200, new DeviceToggleMuteResponse
                {
                    Success = true,
                    DeviceId = targetDeviceId,
                    IsMuted = isMuted
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendJsonResponseAsync(response, 400, new { success = false, error = ex.Message }).ConfigureAwait(false);
            }
        }

        private async Task HandleGetSessionsAsync(HttpListenerResponse response)
        {
            var sessions = _sessionService?.GetActiveSessions() ?? Array.Empty<AudioSessionGroupInfo>();
            var dtos = sessions.Select(s => new ApiAudioSessionDto
            {
                GroupKey = s.GroupKey,
                ProcessId = s.PrimaryProcessId,
                ProcessName = s.ProcessName,
                DisplayName = s.DisplayName,
                Volume = s.Volume,
                VolumePercent = (int)Math.Round(s.Volume * 100),
                IsMuted = s.IsMuted,
                PeakValue = s.PeakValue,
                IconPath = s.IconPath
            }).ToList();
            await SendJsonResponseAsync(response, 200, dtos).ConfigureAwait(false);
        }

        private async Task HandleSessionVolumeAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            var req = await ReadJsonBodyAsync<SessionVolumeRequest>(request).ConfigureAwait(false);
            if (req == null)
            {
                await SendJsonResponseAsync(response, 400, new SessionVolumeResponse { Success = false }).ConfigureAwait(false);
                return;
            }
            if (_sessionService == null)
            {
                await SendJsonResponseAsync(response, 503, new SessionVolumeResponse { Success = false }).ConfigureAwait(false);
                return;
            }

            var sessions = _sessionService.GetActiveSessions();
            AudioSessionGroupInfo? session = null;
            if (req.ProcessId.HasValue && req.ProcessId.Value > 0)
            {
                session = sessions.FirstOrDefault(s => s.PrimaryProcessId == req.ProcessId.Value);
            }
            if (session == null && !string.IsNullOrWhiteSpace(req.ProcessName))
            {
                var targetName = req.ProcessName.Trim();
                var cleanName = targetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? targetName[..^4]
                    : targetName;

                session = sessions.FirstOrDefault(s =>
                    s.ProcessName.Equals(targetName, StringComparison.OrdinalIgnoreCase) ||
                    s.ProcessName.Equals(cleanName, StringComparison.OrdinalIgnoreCase) ||
                    s.ProcessName.Equals(cleanName + ".exe", StringComparison.OrdinalIgnoreCase) ||
                    s.DisplayName.Equals(targetName, StringComparison.OrdinalIgnoreCase));
            }

            if (session == null)
            {
                var targetName = req.ProcessName?.Trim();
                if ((string.IsNullOrWhiteSpace(targetName) || targetName.Equals("master", StringComparison.OrdinalIgnoreCase)) && _deviceService != null)
                {
                    var dev = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                           ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
                    if (dev != null)
                    {
                        if (req.IsMuted.HasValue)
                        {
                            _deviceService.SetMasterMute(dev.Id, req.IsMuted.Value);
                        }

                        float finalVol = dev.MasterVolume;
                        if (req.IsDelta)
                        {
                            float delta = (req.DeltaPercent ?? req.VolumePercent ?? 0) / 100f;
                            finalVol = Math.Clamp(dev.MasterVolume + delta, 0f, 1f);
                            _deviceService.SetMasterVolume(dev.Id, finalVol);
                        }
                        else if (req.VolumePercent.HasValue)
                        {
                            finalVol = Math.Clamp(req.VolumePercent.Value / 100f, 0f, 1f);
                            _deviceService.SetMasterVolume(dev.Id, finalVol);
                        }

                        await SendJsonResponseAsync(response, 200, new SessionVolumeResponse
                        {
                            Success = true,
                            ProcessName = "master",
                            VolumePercent = (int)Math.Round(finalVol * 100),
                            IsMuted = req.IsMuted ?? dev.IsMuted
                        }).ConfigureAwait(false);
                        return;
                    }
                }

                await SendJsonResponseAsync(response, 404, new SessionVolumeResponse { Success = false }).ConfigureAwait(false);
                return;
            }

            try
            {
                if (req.IsMuted.HasValue)
                {
                    _sessionService.SetSessionMute(session.GroupKey, req.IsMuted.Value);
                }

                float finalVolume = session.Volume;
                if (req.IsDelta)
                {
                    float delta = (req.DeltaPercent ?? req.VolumePercent ?? 0) / 100f;
                    finalVolume = Math.Clamp(session.Volume + delta, 0f, 1f);
                    _sessionService.SetSessionVolume(session.GroupKey, finalVolume);
                }
                else if (req.VolumePercent.HasValue)
                {
                    finalVolume = Math.Clamp(req.VolumePercent.Value / 100f, 0f, 1f);
                    _sessionService.SetSessionVolume(session.GroupKey, finalVolume);
                }

                await SendJsonResponseAsync(response, 200, new SessionVolumeResponse
                {
                    Success = true,
                    ProcessName = session.ProcessName,
                    ProcessId = session.PrimaryProcessId,
                    VolumePercent = (int)Math.Round(finalVolume * 100),
                    IsMuted = req.IsMuted ?? session.IsMuted
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendJsonResponseAsync(response, 400, new SessionVolumeResponse { Success = false }).ConfigureAwait(false);
                DiagnosticLogger.Instance.LogError($"[LocalApi] Failed to adjust session volume: {ex.Message}", ex);
            }
        }

        private async Task HandleGetChatMixAsync(HttpListenerResponse response)
        {
            if (_chatMixEngine == null)
            {
                var fallback = new ChatMixDto
                {
                    Balance = 0f,
                    GameVolumeScale = 1f,
                    ChatVolumeScale = 1f,
                    IsActive = false
                };
                await SendJsonResponseAsync(response, 200, fallback).ConfigureAwait(false);
                return;
            }

            var state = _chatMixEngine.CurrentState;
            var dto = new ChatMixDto
            {
                Balance = state.Balance,
                GameVolumeScale = state.GameVolumeScale,
                ChatVolumeScale = state.ChatVolumeScale,
                IsActive = state.IsActive
            };
            await SendJsonResponseAsync(response, 200, dto).ConfigureAwait(false);
        }

        private async Task HandlePostChatMixAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            var req = await ReadJsonBodyAsync<ChatMixRequest>(request).ConfigureAwait(false);
            if (_chatMixEngine == null)
            {
                await SendJsonResponseAsync(response, 503, new { success = false, error = "ChatMixEngine unavailable" }).ConfigureAwait(false);
                return;
            }

            try
            {
                if (req != null)
                {
                    if (req.Reset == true)
                    {
                        _chatMixEngine.Reset();
                    }
                    else if (req.Delta.HasValue)
                    {
                        _chatMixEngine.Nudge(req.Delta.Value);
                    }
                    else if (req.Balance.HasValue)
                    {
                        _chatMixEngine.SetBalance(req.Balance.Value);
                    }
                }

                var state = _chatMixEngine.CurrentState;
                var dto = new ChatMixDto
                {
                    Balance = state.Balance,
                    GameVolumeScale = state.GameVolumeScale,
                    ChatVolumeScale = state.ChatVolumeScale,
                    IsActive = state.IsActive
                };
                await SendJsonResponseAsync(response, 200, dto).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendJsonResponseAsync(response, 400, new { success = false, error = ex.Message }).ConfigureAwait(false);
            }
        }

        private async Task HandleProfileApplyAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            var req = await ReadJsonBodyAsync<ProfileApplyRequest>(request).ConfigureAwait(false);
            if (_profileManager == null)
            {
                await SendJsonResponseAsync(response, 503, new ProfileApplyResponse { Success = false, Message = "ProfileManager unavailable" }).ConfigureAwait(false);
                return;
            }

            string? targetId = req?.ProfileId;
            string? targetName = req?.ProfileName;

            if (string.IsNullOrWhiteSpace(targetId) && !string.IsNullOrWhiteSpace(targetName))
            {
                var found = _profileManager.Profiles.FirstOrDefault(p =>
                    p.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase));
                if (found != null)
                {
                    targetId = found.Id;
                    targetName = found.Name;
                }
            }

            if (string.IsNullOrWhiteSpace(targetId))
            {
                await SendJsonResponseAsync(response, 404, new ProfileApplyResponse { Success = false, Message = "Profile not found" }).ConfigureAwait(false);
                return;
            }

            try
            {
                bool success = _profileManager.ActivateProfile(targetId);
                await SendJsonResponseAsync(response, success ? 200 : 400, new ProfileApplyResponse
                {
                    Success = success,
                    ProfileId = targetId,
                    ProfileName = targetName,
                    Message = success ? "Profile activated successfully" : "Failed to activate profile"
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendJsonResponseAsync(response, 400, new ProfileApplyResponse
                {
                    Success = false,
                    ProfileId = targetId,
                    ProfileName = targetName,
                    Message = ex.Message
                }).ConfigureAwait(false);
            }
        }

        private async Task HandleWebSocketClientAsync(WebSocketClientSession session, CancellationToken ct)
        {
            _activeSessions.TryAdd(session, 0);
            DiagnosticLogger.Instance.LogInfo($"[LocalApi] WebSocket client connected. Active connections: {_activeSessions.Count}");

            try
            {
                var welcome = ApiEventMessage.Create("connected", new
                {
                    version = AppInfo.Version,
                    serverTime = DateTime.UtcNow
                });
                var welcomeJson = JsonSerializer.Serialize(welcome, _jsonOptions);
                var welcomeBytes = Encoding.UTF8.GetBytes(welcomeJson);
                await session.SendAsync(new ArraySegment<byte>(welcomeBytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);

                var buffer = new byte[4096];
                while (session.IsOpen && !ct.IsCancellationRequested)
                {
                    var result = await session.Socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await session.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", ct).ConfigureAwait(false);
                        break;
                    }
                    else if (result.MessageType == WebSocketMessageType.Text)
                    {
                        var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        if (text.Contains("ping", StringComparison.OrdinalIgnoreCase))
                        {
                            var pong = ApiEventMessage.Create("pong", new { timestamp = DateTime.UtcNow });
                            var pongJson = JsonSerializer.Serialize(pong, _jsonOptions);
                            var pongBytes = Encoding.UTF8.GetBytes(pongJson);
                            await session.SendAsync(new ArraySegment<byte>(pongBytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[LocalApi] WebSocket client error: {ex.Message}", ex);
            }
            finally
            {
                _activeSessions.TryRemove(session, out _);
                session.Dispose();
                DiagnosticLogger.Instance.LogInfo($"[LocalApi] WebSocket client disconnected. Active connections: {_activeSessions.Count}");
            }
        }

        private void SubscribeEvents()
        {
            if (_deviceService != null)
            {
                _deviceService.DevicesChanged += OnDevicesChanged;
                _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
                _deviceService.DeviceVolumeChanged += OnDeviceVolumeChanged;
            }
            if (_sessionService != null)
            {
                _sessionService.SessionVolumeChanged += OnSessionVolumeChanged;
                _sessionService.SessionsChanged += OnSessionsChanged;
            }
            if (_chatMixEngine != null)
            {
                _chatMixEngine.BalanceChanged += OnChatMixBalanceChanged;
            }
            if (_profileManager != null)
            {
                _profileManager.ActiveProfileChanged += OnActiveProfileChanged;
            }
        }

        private void UnsubscribeEvents()
        {
            if (_deviceService != null)
            {
                _deviceService.DevicesChanged -= OnDevicesChanged;
                _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
                _deviceService.DeviceVolumeChanged -= OnDeviceVolumeChanged;
            }
            if (_sessionService != null)
            {
                _sessionService.SessionVolumeChanged -= OnSessionVolumeChanged;
                _sessionService.SessionsChanged -= OnSessionsChanged;
            }
            if (_chatMixEngine != null)
            {
                _chatMixEngine.BalanceChanged -= OnChatMixBalanceChanged;
            }
            if (_profileManager != null)
            {
                _profileManager.ActiveProfileChanged -= OnActiveProfileChanged;
            }
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            _ = BroadcastAsync(ApiEventMessage.Create("device_changed", new { reason = "devices_changed" }));
        }

        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
        {
            _ = BroadcastAsync(ApiEventMessage.Create("device_changed", new
            {
                deviceId = e.DeviceId,
                role = e.Role.ToString()
            }));
        }

        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e)
        {
            _ = BroadcastAsync(ApiEventMessage.Create("volume_changed", new
            {
                deviceId = e.DeviceId,
                volume = e.Volume,
                volumePercent = (int)Math.Round(e.Volume * 100),
                isMuted = e.IsMuted
            }));

            if (_deviceService != null)
            {
                try
                {
                    var captureDevices = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                    if (captureDevices.Any(d => d.Id == e.DeviceId))
                    {
                        _ = BroadcastAsync(ApiEventMessage.Create("mic_muted", new
                        {
                            deviceId = e.DeviceId,
                            isMuted = e.IsMuted
                        }));
                    }
                }
                catch { }
            }
        }

        private void OnSessionVolumeChanged(object? sender, (string GroupKey, float Volume, bool IsMuted) e)
        {
            _ = BroadcastAsync(ApiEventMessage.Create("volume_changed", new
            {
                groupKey = e.GroupKey,
                volume = e.Volume,
                volumePercent = (int)Math.Round(e.Volume * 100),
                isMuted = e.IsMuted
            }));
        }

        private void OnSessionsChanged(object? sender, EventArgs e)
        {
            _ = BroadcastAsync(ApiEventMessage.Create("sessions_changed", new { reason = "sessions_updated" }));
        }

        private void OnChatMixBalanceChanged(object? sender, ChatMixState e)
        {
            _ = BroadcastAsync(ApiEventMessage.Create("chatmix_changed", new
            {
                balance = e.Balance,
                gameVolumeScale = e.GameVolumeScale,
                chatVolumeScale = e.ChatVolumeScale,
                isActive = e.IsActive
            }));
        }

        private void OnActiveProfileChanged(object? sender, AudioProfile? e)
        {
            _ = BroadcastAsync(ApiEventMessage.Create("profile_changed", new
            {
                profileId = e?.Id,
                profileName = e?.Name
            }));
        }

        private static async Task<T?> ReadJsonBodyAsync<T>(HttpListenerRequest request)
        {
            if (!request.HasEntityBody) return default;
            using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
            var json = await reader.ReadToEndAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return default;
            return JsonSerializer.Deserialize<T>(json, _jsonOptions);
        }

        private static async Task SendJsonResponseAsync<T>(HttpListenerResponse response, int statusCode, T body)
        {
            try
            {
                response.StatusCode = statusCode;
                response.ContentType = "application/json; charset=utf-8";
                var json = JsonSerializer.Serialize(body, _jsonOptions);
                var bytes = Encoding.UTF8.GetBytes(json);
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                await response.OutputStream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[LocalApi] Failed to send JSON response: {ex.Message}", ex);
            }
            finally
            {
                try { response.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            StopAsync().GetAwaiter().GetResult();
            GC.SuppressFinalize(this);
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        private sealed class WebSocketClientSession : IDisposable
        {
            private readonly WebSocket _socket;
            private readonly SemaphoreSlim _sendLock = new(1, 1);

            public WebSocketClientSession(WebSocket socket)
            {
                _socket = socket;
            }

            public WebSocket Socket => _socket;
            public bool IsOpen => _socket.State == WebSocketState.Open;

            public async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool endOfMessage, CancellationToken ct)
            {
                if (!IsOpen) return;
                await _sendLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (IsOpen)
                    {
                        await _socket.SendAsync(buffer, type, endOfMessage, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _sendLock.Release();
                }
            }

            public void Dispose()
            {
                try { _socket.Dispose(); } catch { }
                _sendLock.Dispose();
            }
        }
    }
}
