using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Shared PII/secret redactor for diagnostic logs and support bundles.
    /// </summary>
    public static class DiagnosticRedactor
    {
        private static readonly string? UserProfilePath = ResolveUserProfilePath();
        private static readonly string? UserProfilePathForwardSlash = UserProfilePath?.Replace('\\', '/');
        private static readonly string? UserProfilePathJsonEscaped = UserProfilePath?.Replace("\\", "\\\\");

        private static readonly Regex EmailRegex = new(
            @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex BearerTokenRegex = new(
            @"\bBearer\s+[A-Za-z0-9\-._~+/]+=*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex Ipv4Regex = new(
            @"\b(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Matches full 8-group IPv6 or compressed (::) IPv6, including optional IPv4-mapped suffix and zone ID.
        private static readonly Regex Ipv6Regex = new(
            @"(?<![0-9A-Za-z_:])(?:(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){0,6}[0-9A-Fa-f]{0,4}::(?:[0-9A-Fa-f]{1,4}:){0,6}(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)|(?:[0-9A-Fa-f]{1,4}:){0,6}[0-9A-Fa-f]{0,4}::(?:[0-9A-Fa-f]{1,4}:){0,6}[0-9A-Fa-f]{0,4})(?:%[0-9A-Za-z._\-]+)?(?![0-9A-Za-z_:])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static string? ResolveUserProfilePath()
        {
            try
            {
                string path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return string.IsNullOrWhiteSpace(path)
                    ? null
                    : path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Redacts %USERPROFILE% paths (case-insensitive), email addresses, Bearer tokens,
        /// and non-loopback IPv4/IPv6 addresses (preserving 127.0.0.1 and ::1).
        /// </summary>
        public static string Redact(string? input)
        {
            if (string.IsNullOrEmpty(input))
                return string.Empty;

            string result = input;

            if (!string.IsNullOrEmpty(UserProfilePath))
            {
                if (!string.IsNullOrEmpty(UserProfilePathJsonEscaped) &&
                    !string.Equals(UserProfilePathJsonEscaped, UserProfilePath, StringComparison.Ordinal) &&
                    result.Contains(UserProfilePathJsonEscaped, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Replace(UserProfilePathJsonEscaped, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
                }

                if (result.Contains(UserProfilePath, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Replace(UserProfilePath, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
                }

                if (!string.IsNullOrEmpty(UserProfilePathForwardSlash) &&
                    !string.Equals(UserProfilePathForwardSlash, UserProfilePath, StringComparison.Ordinal) &&
                    result.Contains(UserProfilePathForwardSlash, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Replace(UserProfilePathForwardSlash, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
                }
            }

            result = EmailRegex.Replace(result, "[REDACTED_EMAIL]");
            result = BearerTokenRegex.Replace(result, "Bearer [REDACTED]");

            result = Ipv6Regex.Replace(result, static match =>
            {
                string candidate = match.Value;
                if (candidate == "::")
                    return candidate;

                if (IPAddress.TryParse(candidate, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    return IPAddress.IsLoopback(ip) ? candidate : "[REDACTED_IP]";
                }

                return candidate;
            });

            result = Ipv4Regex.Replace(result, static match =>
            {
                string candidate = match.Value;
                return candidate == "127.0.0.1" ? candidate : "[REDACTED_IP]";
            });

            return result;
        }

        /// <summary>
        /// Returns a deterministic 12-character lowercase hex SHA-256 hash of a device ID.
        /// </summary>
        public static string HashDeviceId(string? deviceId)
        {
            if (string.IsNullOrEmpty(deviceId))
                return string.Empty;

            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(deviceId));
            return Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
        }
    }
}
