using System;
using System.IO;
using System.Text;
using System.Threading;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Crash-safe atomic file writer using WriteThrough + Flush(true) + File.Replace/File.Move.
    /// Guarantees readers never see truncated or partially written files even on sudden power loss.
    /// </summary>
    public static class AtomicFile
    {
        public static void WriteAllText(string path, string content, string? backupPath = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Target path cannot be null or empty.", nameof(path));

            string fullPath = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = Path.Combine(dir ?? ".", $"{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(content ?? string.Empty);
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                const int maxAttempts = 5;
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    try
                    {
                        if (File.Exists(fullPath))
                        {
                            File.Replace(tempPath, fullPath, backupPath, ignoreMetadataErrors: true);
                        }
                        else
                        {
                            File.Move(tempPath, fullPath);
                        }
                        break;
                    }
                    catch (IOException) when (attempt < maxAttempts)
                    {
                        Thread.Sleep(10 * attempt);
                    }
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }
    }
}
