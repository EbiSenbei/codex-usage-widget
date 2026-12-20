using System.IO;

namespace CodexUsageWidget.Infrastructure.Codex;

internal sealed record CodexExecutable(string Path, string Source);

internal static class CodexExecutableLocator
{
    private const string OverrideVariable = "CODEX_USAGE_WIDGET_CODEX_PATH";

    public static string Resolve() => FindCandidates()[0].Path;

    public static IReadOnlyList<CodexExecutable> FindCandidates() => FindCandidates(
        Environment.GetEnvironmentVariable(OverrideVariable),
        Environment.GetEnvironmentVariable("PATH") ?? string.Empty,
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        AppContext.BaseDirectory);

    internal static IReadOnlyList<CodexExecutable> FindCandidates(
        string? configuredPath, string searchPath, string roamingData, string localData, string baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var expandedPath = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
            if (!File.Exists(expandedPath))
            {
                throw new FileNotFoundException(
                    $"The Codex executable configured in {OverrideVariable} does not exist.",
                    expandedPath);
            }

            return [new(Path.GetFullPath(expandedPath), "Override")];
        }

        var candidates = new List<CodexExecutable>();
        void Add(string path, string source)
        {
            if (File.Exists(path) && !candidates.Any(item =>
                    string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)))
                candidates.Add(new(Path.GetFullPath(path), source));
        }

        foreach (var rawDirectory in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            foreach (var candidate in new[] { "codex.cmd", "codex.exe", "codex.bat" })
            {
                try
                {
                    Add(Path.Combine(directory, candidate), "Path");
                }
                catch (ArgumentException)
                {
                    // Ignore malformed PATH entries and continue searching.
                }
            }
        }

        Add(Path.Combine(roamingData, "npm", "codex.cmd"), "Npm");
        var desktopBin = Path.Combine(localData, "OpenAI", "Codex", "bin");
        try
        {
            if (Directory.Exists(desktopBin))
                foreach (var directory in new DirectoryInfo(desktopBin).GetDirectories()
                             .OrderByDescending(item => item.LastWriteTimeUtc).ThenBy(item => item.Name, StringComparer.Ordinal))
                    Add(Path.Combine(directory.FullName, "codex.exe"), "Desktop");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // App-managed version directories are optional; still try the stable path and bundle.
        }
        Add(Path.Combine(desktopBin, "codex.exe"), "Desktop");
        Add(Path.Combine(baseDirectory, "codex", "codex.exe"), "Bundled");
        if (candidates.Count == 0)
            throw new FileNotFoundException(
                "Codex CLI was not found. Install Codex or restore the bundled codex folder.");
        return candidates;
    }
}
