using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    public record DiagnosticBundleOptions(bool IncludeSettings = true, bool IncludeLogs = true);

    /// <summary>
    /// F-2 Diagnostic Support Bundle Builder: produces a redacted, atomic ZIP archive containing
    /// system info, hashed device inventory, hotkey registration status, redacted settings, and logs.
    /// </summary>
    public static class DiagnosticBundleBuilder
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        private static readonly Regex LocalApiTokenJsonRegex = new(
            @"(""LocalApiToken""\s*:\s*"")[^""]*("")",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string DefaultFileName => $"QAS-Diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip";

        public static Task<string> BuildBundleAsync(
            string outputZipPath,
            SettingsManager settingsManager,
            IAudioDeviceService? deviceService = null,
            IGlobalHotkeyService? hotkeyService = null,
            DiagnosticBundleOptions? options = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(outputZipPath))
                throw new ArgumentException("Output zip path is required.", nameof(outputZipPath));
            if (settingsManager == null)
                throw new ArgumentNullException(nameof(settingsManager));

            var effectiveOptions = options ?? new DiagnosticBundleOptions();

            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                string fullOutputPath = Path.GetFullPath(outputZipPath);
                string? outputDir = Path.GetDirectoryName(fullOutputPath);
                if (!string.IsNullOrEmpty(outputDir))
                {
                    Directory.CreateDirectory(outputDir);
                }

                string tempZipPath = $"{fullOutputPath}.{Guid.NewGuid():N}.tmp";

                try
                {
                    using (var fs = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
                    {
                        ct.ThrowIfCancellationRequested();
                        WriteTextEntry(archive, "system.json", BuildSystemJson());

                        ct.ThrowIfCancellationRequested();
                        WriteTextEntry(archive, "devices.json", BuildDevicesJson(deviceService));

                        ct.ThrowIfCancellationRequested();
                        WriteTextEntry(archive, "hotkeys.json", BuildHotkeysJson(hotkeyService));

                        if (effectiveOptions.IncludeSettings)
                        {
                            ct.ThrowIfCancellationRequested();
                            WriteTextEntry(archive, "settings.json", BuildRedactedSettingsJson(settingsManager));
                        }

                        if (effectiveOptions.IncludeLogs)
                        {
                            ct.ThrowIfCancellationRequested();
                            AddRedactedLogs(archive, ct);
                        }

                        ct.ThrowIfCancellationRequested();
                        WriteTextEntry(archive, "README.txt", BuildReadme(effectiveOptions));
                    }

                    ct.ThrowIfCancellationRequested();
                    File.Move(tempZipPath, fullOutputPath, overwrite: true);
                    return fullOutputPath;
                }
                finally
                {
                    if (File.Exists(tempZipPath))
                    {
                        try { File.Delete(tempZipPath); } catch { }
                    }
                }
            }, ct);
        }

        private static string BuildSystemJson()
        {
            var payload = new
            {
                product = AppInfo.ProductName,
                appVersion = AppInfo.Version,
                osVersion = Environment.OSVersion.ToString(),
                osDescription = RuntimeInformation.OSDescription,
                osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
                processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                dotnetVersion = RuntimeInformation.FrameworkDescription,
                cpuCount = Environment.ProcessorCount,
                generatedAtUtc = DateTime.UtcNow.ToString("O")
            };

            return DiagnosticRedactor.Redact(JsonSerializer.Serialize(payload, JsonOptions));
        }

        private static string BuildDevicesJson(IAudioDeviceService? deviceService)
        {
            if (deviceService == null)
            {
                return JsonSerializer.Serialize(new
                {
                    render = Array.Empty<object>(),
                    capture = Array.Empty<object>()
                }, JsonOptions);
            }

            static List<object> MapDevices(IAudioDeviceService svc, EDataFlow flow)
            {
                var list = new List<object>();
                try
                {
                    foreach (var d in svc.GetActiveDevices(flow))
                    {
                        list.Add(new
                        {
                            idHash = DiagnosticRedactor.HashDeviceId(d.Id),
                            name = DiagnosticRedactor.Redact(d.Name),
                            displayName = DiagnosticRedactor.Redact(d.DisplayName),
                            dataFlow = d.DataFlow.ToString(),
                            state = d.State.ToString(),
                            isDefaultConsole = d.IsDefaultConsole,
                            isDefaultCommunications = d.IsDefaultCommunications,
                            masterVolume = d.MasterVolume,
                            isMuted = d.IsMuted,
                            isHidden = d.IsHidden,
                            isBluetooth = d.IsBluetooth,
                            batteryLevelPercent = d.BatteryLevelPercent
                        });
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }

                return list;
            }

            var payload = new
            {
                render = MapDevices(deviceService, EDataFlow.eRender),
                capture = MapDevices(deviceService, EDataFlow.eCapture)
            };

            return JsonSerializer.Serialize(payload, JsonOptions);
        }

        private static string BuildHotkeysJson(IGlobalHotkeyService? hotkeyService)
        {
            if (hotkeyService?.HotkeyDetails == null)
            {
                return "[]";
            }

            var entries = hotkeyService.HotkeyDetails.Values
                .Select(h => new
                {
                    name = h.Name,
                    keyCombination = h.KeyCombination,
                    isRegistered = h.IsRegistered,
                    lastWin32Error = h.LastWin32Error,
                    errorDescription = DiagnosticRedactor.Redact(h.ErrorDescription)
                })
                .ToList();

            return JsonSerializer.Serialize(entries, JsonOptions);
        }

        private static string BuildRedactedSettingsJson(SettingsManager settingsManager)
        {
            var current = settingsManager.CurrentSettings;
            string rawJson;
            lock (current)
            {
                rawJson = JsonSerializer.Serialize(current, JsonOptions);
            }

            string tokenRedacted = LocalApiTokenJsonRegex.Replace(rawJson, "$1[REDACTED]$2");
            return DiagnosticRedactor.Redact(tokenRedacted);
        }

        private static void AddRedactedLogs(ZipArchive archive, CancellationToken ct)
        {
            string? logDir = Path.GetDirectoryName(DiagnosticLogger.Instance.LogFilePath);
            if (string.IsNullOrWhiteSpace(logDir) || !Directory.Exists(logDir))
                return;

            IEnumerable<string> logFiles;
            try
            {
                logFiles = Directory.EnumerateFiles(logDir, "*.log", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return;
            }

            foreach (string logFile in logFiles)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    string content = reader.ReadToEnd();
                    string redacted = DiagnosticRedactor.Redact(content);
                    string entryName = $"logs/{Path.GetFileName(logFile)}";
                    WriteTextEntry(archive, entryName, redacted);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }

        private static string BuildReadme(DiagnosticBundleOptions options)
        {
            var sb = new StringBuilder();
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{AppInfo.ProductName} Diagnostic Bundle");
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Version: {AppInfo.Version}");
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
            sb.AppendLine();
            sb.AppendLine("Contents:");
            sb.AppendLine("  - system.json   : OS, .NET runtime, app version, and CPU count");
            sb.AppendLine("  - devices.json  : Active playback/recording devices (device IDs are SHA-256 hashed)");
            sb.AppendLine("  - hotkeys.json  : Global hotkey registration status and Win32 error codes");
            if (options.IncludeSettings)
                sb.AppendLine("  - settings.json : Application settings with secrets and personal data redacted");
            if (options.IncludeLogs)
                sb.AppendLine("  - logs/*.log    : Diagnostic log files with personal data redacted");
            sb.AppendLine();
            sb.AppendLine("Privacy Notice:");
            sb.AppendLine("  User profile paths (%USERPROFILE%), email addresses, Bearer/API tokens,");
            sb.AppendLine("  and non-loopback IP addresses have been automatically redacted.");
            return sb.ToString();
        }

        private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var entryStream = entry.Open();
            using var writer = new StreamWriter(entryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(content);
        }
    }
}
