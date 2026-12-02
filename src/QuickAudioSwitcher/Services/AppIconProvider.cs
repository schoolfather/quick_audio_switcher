using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// The icon of the application behind an audio session (Chrome, Discord, Spotify...), so the mixer rows can be
    /// recognised at a glance. Icons are small, frozen images cached in a bounded 128-item LRU cache by file path;
    /// anything that cannot be read just gives no icon and the row keeps working.
    /// </summary>
    public static class AppIconProvider
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int MaxCacheEntries = 128;

        private static readonly object CacheLock = new();
        private static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource? Value)>> CacheMap = new(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<(string Key, ImageSource? Value)> CacheLru = new();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(nint handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(nint process, int flags, StringBuilder exeName, ref int size);

        /// <summary>The executable of a running process, or null (gone, or not allowed to look).</summary>
        public static string? GetExecutablePath(int processId)
        {
            if (processId <= 0) return null;
            nint handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == nint.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        /// <summary>The icon for a session: the icon file the app declared, else the icon of its executable.</summary>
        public static ImageSource? GetIcon(string? declaredIconPath, int processId)
        {
            try
            {
                string? path = ResolveDeclaredPath(declaredIconPath);
                path ??= GetExecutablePath(processId);
                if (path == null) return null;

                lock (CacheLock)
                {
                    if (CacheMap.TryGetValue(path, out var existing))
                    {
                        CacheLru.Remove(existing);
                        CacheLru.AddFirst(existing);
                        return existing.Value.Value;
                    }
                }

                ImageSource? loaded = Load(path);

                lock (CacheLock)
                {
                    if (CacheMap.TryGetValue(path, out var existing))
                    {
                        CacheLru.Remove(existing);
                        CacheLru.AddFirst(existing);
                        return existing.Value.Value;
                    }

                    if (CacheMap.Count >= MaxCacheEntries && CacheLru.Last != null)
                    {
                        var oldest = CacheLru.Last;
                        CacheLru.RemoveLast();
                        CacheMap.Remove(oldest.Value.Key);
                    }

                    var node = new LinkedListNode<(string Key, ImageSource? Value)>((path, loaded));
                    CacheLru.AddFirst(node);
                    CacheMap[path] = node;
                }

                return loaded;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
        }

        /// <summary>
        /// Resolves the real Windows application icon for an SMTC media source (matching an active audio session
        /// or a running process matching <paramref name="sourceAppId"/> / <paramref name="sourceAppName"/>).
        /// </summary>
        public static ImageSource? GetIconForSource(
            string? sourceAppId,
            string? sourceAppName,
            IEnumerable<AudioSessionGroupInfo>? sessions)
        {
            try
            {
                string idLower = (sourceAppId ?? "").ToLowerInvariant();
                string nameLower = (sourceAppName ?? "").ToLowerInvariant();

                if (sessions != null)
                {
                    foreach (var s in sessions)
                    {
                        string procLower = (s.ProcessName ?? "").ToLowerInvariant();
                        string dispLower = (s.DisplayName ?? "").ToLowerInvariant();
                        if ((!string.IsNullOrEmpty(nameLower) && (procLower.Contains(nameLower) || dispLower.Contains(nameLower))) ||
                            (!string.IsNullOrEmpty(idLower) && !string.IsNullOrEmpty(procLower) && idLower.Contains(procLower)))
                        {
                            var icon = GetIcon(s.IconPath, s.PrimaryProcessId);
                            if (icon != null) return icon;
                        }
                    }
                }

                // Fallback: look up running process matching sourceAppName / AUMID token
                string candidate = !string.IsNullOrEmpty(idLower) && idLower.EndsWith(".exe", StringComparison.Ordinal)
                    ? Path.GetFileNameWithoutExtension(idLower)
                    : nameLower switch
                    {
                        "chrome" => "chrome",
                        "edge" => "msedge",
                        "brave" => "brave",
                        "firefox" => "firefox",
                        "opera" => "opera",
                        "vivaldi" => "vivaldi",
                        "coccoc" => "browser",
                        "spotify" => "Spotify",
                        "vlc" => "vlc",
                        _ => nameLower
                    };

                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    var procs = System.Diagnostics.Process.GetProcessesByName(candidate);
                    try
                    {
                        foreach (var p in procs)
                        {
                            var icon = GetIcon(null, p.Id);
                            if (icon != null) return icon;
                        }
                    }
                    finally
                    {
                        foreach (var p in procs) p.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            return null;
        }

        /// <summary>Audio sessions often declare "C:\path\app.exe,-123" or "@{package?ms-resource:...}"; keep only plain files.</summary>
        private static string? ResolveDeclaredPath(string? declared)
        {
            if (string.IsNullOrWhiteSpace(declared)) return null;
            string p = declared.Trim().Trim('"');
            if (p.StartsWith("@")) return null;
            int comma = p.LastIndexOf(',');
            if (comma > 2) p = p[..comma];
            return File.Exists(p) ? p : null;
        }

        private static ImageSource? Load(string path)
        {
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg" or ".ico")
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 48;
                    bmp.UriSource = new Uri(path);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }

                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon == null) return null;
                var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(48, 48));
                source.Freeze();
                return source;
            }
            catch
            {
                return null; // protected package folders, missing files...: no icon is fine
            }
        }
    }
}
