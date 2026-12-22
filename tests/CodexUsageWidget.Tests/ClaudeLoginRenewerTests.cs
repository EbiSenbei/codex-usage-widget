using CodexUsageWidget.Infrastructure.Claude;

namespace CodexUsageWidget.Tests;

public sealed class ClaudeLoginRenewerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CodexUsageWidget.Tests", Guid.NewGuid().ToString("N"));

    private string Create(string relativePath, int ageInDays = 0)
    {
        var path = Path.GetFullPath(Path.Combine(_root, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageInDays));
        return path;
    }

    [Fact]
    public void FindsNewestDesktopCopyAndPrefersPath()
    {
        Assert.Null(ClaudeExecutableLocator.Find("", _root));
        Create("Claude-Data/claude_test/claude-code/2.0.0/abc/claude.exe", ageInDays: 2);
        var newest = Create("Claude-Data/claude_test/claude-code/2.1.0/def/claude.exe");
        Assert.Equal(newest, ClaudeExecutableLocator.Find("", _root));

        var installed = Create("bin/claude.exe", ageInDays: 9);
        Assert.Equal(installed, ClaudeExecutableLocator.Find(Path.GetDirectoryName(installed)!, _root));
    }

    [Fact]
    public void RunsOnlyTheLocalUsageCommandWithoutInheritedClaudeSettings()
    {
        const string variable = "CLAUDE_CODE_WIDGET_TEST";
        Environment.SetEnvironmentVariable(variable, "1");
        try
        {
            var info = ClaudeLoginRenewer.CreateStartInfo("claude.exe");
            Assert.Equal(["-p", "/usage"], info.ArgumentList.Take(2));
            Assert.True(info.CreateNoWindow);
            Assert.DoesNotContain(info.Environment.Keys, name =>
                name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) { Directory.Delete(_root, recursive: true); }
    }
}
