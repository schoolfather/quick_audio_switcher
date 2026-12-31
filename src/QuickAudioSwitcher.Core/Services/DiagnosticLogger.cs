using System;
using System.IO;
using System.Text;

namespace QuickAudioSwitcher.Core.Services
{
    public interface IDiagnosticLogger
    {
        void LogInfo(string message);
        void LogWarning(string message);
        void LogError(string message, Exception? ex = null);
    }

    public class DiagnosticLogger : IDiagnosticLogger
    {
        private static readonly Lazy<DiagnosticLogger> _instance = new(() => new DiagnosticLogger(Environment.GetEnvironmentVariable("QAS_TEST_LOG_PATH")));
        public static DiagnosticLogger Instance => _instance.Value;

        private readonly string _logFilePath;
        private readonly object _lock = new();
        private const long MaxFileSizeBytes = 1 * 1024 * 1024; // 1MB per file
        private const int MaxBackupFiles = 2; // diagnostic.log + .1.log + .2.log (~3MB max total)
        public string LogFilePath => _logFilePath;

        private static string SanitizePersonalData(string content) => DiagnosticRedactor.Redact(content);

        public DiagnosticLogger(string? customPath = null)
        {
            if (!string.IsNullOrWhiteSpace(customPath))
            {
                _logFilePath = customPath;
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dir = Path.Combine(localAppData, "QuickAudioSwitcher", "logs");
                _logFilePath = Path.Combine(dir, "diagnostic.log");
            }

            try
            {
                string? dir = Path.GetDirectoryName(_logFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                if (!File.Exists(_logFilePath))
                {
                    File.WriteAllText(_logFilePath, $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff UTC}] [INFO] Diagnostic log initialized.{Environment.NewLine}", Encoding.UTF8);
                }
            }
            catch { }
        }

        public void LogInfo(string message) => WriteEntry("INFO", message);
        public void LogWarning(string message) => WriteEntry("WARN", message);
        public void LogError(string message, Exception? ex = null)
        {
            var sb = new StringBuilder(message);
            if (ex != null)
            {
                sb.AppendLine();
                sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"Exception: {ex.GetType().FullName}: {ex.Message}");
                if (!string.IsNullOrEmpty(ex.StackTrace))
                {
                    sb.AppendLine();
                    sb.Append(ex.StackTrace);
                }
                if (ex.InnerException != null)
                {
                    sb.AppendLine();
                    sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"Inner: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}");
                }
            }
            WriteEntry("ERROR", sb.ToString());
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime WindowStart, int Count)> _swallowed = new();
        private static readonly TimeSpan SwallowWindow = TimeSpan.FromMinutes(1);
        private const int MaxSwallowedPerWindow = 3;

        /// <summary>
        /// For exceptions that are deliberately tolerated (device unplugged mid-call, process exited, etc.).
        /// Rate-limited per call site (3 entries/minute) so hot polling loops cannot flood the log,
        /// but failures are no longer invisible.
        /// </summary>
        public void LogSwallowed(Exception ex, [System.Runtime.CompilerServices.CallerFilePath] string file = "",
            [System.Runtime.CompilerServices.CallerMemberName] string member = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            string site = $"{Path.GetFileNameWithoutExtension(file)}.{member}:{line}";
            var now = DateTime.UtcNow;
            var entry = _swallowed.AddOrUpdate(site,
                _ => (now, 1),
                (_, old) => now - old.WindowStart > SwallowWindow ? (now, 1) : (old.WindowStart, old.Count + 1));
            if (entry.Count > MaxSwallowedPerWindow) return;

            WriteEntry("WARN", $"[Swallowed] {site}: {ex.GetType().Name}: {ex.Message}");
        }

        private void WriteEntry(string level, string content)
        {
            lock (_lock)
            {
                try
                {
                    RotateIfNeeded();
                    string sanitized = SanitizePersonalData(content);
                    string line = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff UTC}] [{level}] {sanitized}{Environment.NewLine}";
                    File.AppendAllText(_logFilePath, line, Encoding.UTF8);
                }
                catch
                {
                    // Defensive: logging must never throw
                }
            }
        }

        private void RotateIfNeeded()
        {
            try
            {
                if (!File.Exists(_logFilePath)) return;

                var fileInfo = new FileInfo(_logFilePath);
                if (fileInfo.Length < MaxFileSizeBytes) return;

                string dir = Path.GetDirectoryName(_logFilePath) ?? "";
                string baseName = Path.GetFileNameWithoutExtension(_logFilePath);
                string ext = Path.GetExtension(_logFilePath);

                for (int i = MaxBackupFiles; i >= 1; i--)
                {
                    string targetPath = Path.Combine(dir, $"{baseName}.{i}{ext}");
                    string sourcePath = i == 1
                        ? _logFilePath
                        : Path.Combine(dir, $"{baseName}.{i - 1}{ext}");

                    if (i == MaxBackupFiles && File.Exists(targetPath))
                    {
                        try { File.Delete(targetPath); } catch { }
                    }

                    if (File.Exists(sourcePath))
                    {
                        try { File.Move(sourcePath, targetPath, overwrite: true); } catch { }
                    }
                }
            }
            catch { }
        }
    }
}
