using System.IO;

namespace CodexUsageWidget.Infrastructure.Claude;

internal static class ClaudeExecutableLocator
{
    public static string? Find() => Find(
        Environment.GetEnvironmentVariable("PATH") ?? string.Empty,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    // Prefers an installed CLI, then the newest copy bundled with Claude Desktop:
    // Claude-Data\<package>\claude-code\<version>\<build>\claude.exe
    internal static string? Find(string searchPath, string localData)
    {
        foreach (var rawDirectory in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var candidate = Path.Combine(directory, "claude.exe");
            if (File.Exists(candidate)) return candidate;
        }

        try
        {
            var root = new DirectoryInfo(Path.Combine(localData, "Claude-Data"));
            if (!root.Exists) return null;
            return root.GetDirectories()
                .Select(package => new DirectoryInfo(Path.Combine(package.FullName, "claude-code")))
                .Where(directory => directory.Exists)
                .SelectMany(directory => directory.GetDirectories())
                .SelectMany(version => version.GetDirectories().Prepend(version))
                .Select(directory => new FileInfo(Path.Combine(directory.FullName, "claude.exe")))
                .Where(file => file.Exists)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Desktop can replace its version directories while they are being listed.
            return null;
        }
    }
}
