using CodexUsageWidget.Infrastructure.Codex;

namespace CodexUsageWidget.Tests;

public sealed class CodexExecutableLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CodexUsageWidget.Tests", Guid.NewGuid().ToString("N"));

    private string Create(string relative)
    {
        var path = Path.GetFullPath(Path.Combine(_root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    private IReadOnlyList<CodexExecutable> Find(string? configured = null, string searchPath = "") =>
        CodexExecutableLocator.FindCandidates(configured, searchPath,
            Path.Combine(_root, "roaming"), Path.Combine(_root, "local"), Path.Combine(_root, "app"));

    [Fact]
    public void DesktopCliIsFoundWithoutPathOrNpm()
    {
        var cli = Create("local/OpenAI/Codex/bin/current/codex.exe");
        Assert.Equal(new CodexExecutable(cli, "Desktop"), Assert.Single(Find()));
    }

    [Fact]
    public void SearchesPathThenNpmThenDesktopThenBundleWithoutDuplicates()
    {
        var pathCli = Create("path/codex.exe");
        var npmCli = Create("roaming/npm/codex.cmd");
        var desktopCli = Create("local/OpenAI/Codex/bin/codex.exe");
        var bundledCli = Create("app/codex/codex.exe");
        var candidates = Find(searchPath: Path.GetDirectoryName(pathCli) + ";" + Path.GetDirectoryName(pathCli));
        Assert.Equal([pathCli, npmCli, desktopCli, bundledCli], candidates.Select(item => item.Path));
        Assert.Equal(["Path", "Npm", "Desktop", "Bundled"], candidates.Select(item => item.Source));
    }

    [Fact]
    public void MostRecentlyInstalledDesktopVersionPrecedesStablePath()
    {
        var older = Create("local/OpenAI/Codex/bin/old/codex.exe");
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(older)!, DateTime.UtcNow.AddDays(-2));
        var newer = Create("local/OpenAI/Codex/bin/new/codex.exe");
        var stable = Create("local/OpenAI/Codex/bin/codex.exe");
        Assert.Equal([newer, older, stable], Find().Select(item => item.Path));
    }

    [Fact]
    public void BundleIsUsedWhenNothingIsInstalled()
    {
        var cli = Create("app/codex/codex.exe");
        Assert.Equal(new CodexExecutable(cli, "Bundled"), Assert.Single(Find()));
    }

    [Fact]
    public void ExplicitPathExcludesFallbacks()
    {
        Create("app/codex/codex.exe");
        var cli = Create("custom/codex.exe");
        Assert.Equal(new CodexExecutable(cli, "Override"), Assert.Single(Find('"' + cli + '"')));
        Assert.Throws<FileNotFoundException>(() => Find(Path.Combine(_root, "missing.exe")));
    }

    [Fact]
    public void MissingCliReportsActionableError() =>
        Assert.Contains("bundled codex folder", Assert.Throws<FileNotFoundException>(() => Find()).Message);

    [Fact]
    public void RelativePathEntriesAreIgnored()
    {
        var cli = Create("app/codex/codex.exe");
        Assert.Equal(cli, Assert.Single(Find(searchPath: ".;;relative")).Path);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
