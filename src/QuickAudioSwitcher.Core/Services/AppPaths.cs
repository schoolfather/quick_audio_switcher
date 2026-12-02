using System;
using System.IO;

namespace QuickAudioSwitcher.Core.Services;

/// <summary>
/// Unified storage paths under %LocalAppData%\QuickAudioSwitcher.
/// </summary>
public static class AppPaths
{
    public static string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QuickAudioSwitcher");

    public static string SettingsFile { get; } = Path.Combine(AppDataDir, "settings.json");
    public static string LogsDir { get; } = Path.Combine(AppDataDir, "logs");
    public static string CacheDir { get; } = Path.Combine(AppDataDir, "cache");
    public static string DiagnosticsDir { get; } = Path.Combine(AppDataDir, "diagnostics");

    /// <summary>
    /// Ensures the specified directory exists, returning the path.
    /// </summary>
    public static string EnsureDirectory(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            Directory.CreateDirectory(path);
        }
        return path;
    }

    /// <summary>
    /// Ensures all standard application data directories exist.
    /// </summary>
    public static void EnsureAllDirectories()
    {
        EnsureDirectory(AppDataDir);
        EnsureDirectory(LogsDir);
        EnsureDirectory(CacheDir);
        EnsureDirectory(DiagnosticsDir);
    }
}
