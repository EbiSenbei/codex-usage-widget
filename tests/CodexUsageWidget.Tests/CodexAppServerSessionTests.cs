using System.ComponentModel;
using CodexUsageWidget.Infrastructure.Codex;

namespace CodexUsageWidget.Tests;

public sealed class CodexAppServerSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CodexUsageWidget.Tests", Guid.NewGuid().ToString("N"));

    private CodexExecutable Server(string name, string source, int? initializeError = null, int? readError = null)
    {
        var directory = Path.Combine(_root, name);
        Directory.CreateDirectory(directory);
        // A local stdio peer without a PowerShell cold start or real Codex dependency.
        var script = """
            while (!WScript.StdIn.AtEndOfStream) {
                var line = WScript.StdIn.ReadLine();
                var match = /"id":(\d+)/.exec(line);
                if (!match) continue;
                var code = line.indexOf('"initialize"') >= 0 ? INITIALIZE_ERROR : READ_ERROR;
                WScript.StdOut.WriteLine('{"id":' + match[1] + (code === 0
                    ? ',"result":{}}' : ',"error":{"code":' + code + ',"message":"test error"}}'));
            }
            """;
        File.WriteAllText(Path.Combine(directory, "server.js"), script
            .Replace("INITIALIZE_ERROR", (initializeError ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("READ_ERROR", (readError ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        var executable = Path.Combine(directory, "codex.cmd");
        File.WriteAllText(executable, "@echo off\r\nif \"%~1\"==\"--version\" echo codex-cli 1.2.3\r\nif \"%~1\"==\"--version\" exit /b 0\r\n\"%SystemRoot%\\System32\\cscript.exe\" //nologo \"%~dp0server.js\"\r\n");
        return new(executable, source);
    }

    [Fact]
    public async Task MissingInstalledExecutableFallsBackAndReportsActualCli()
    {
        var bundled = Server("bundle", "Bundled");
        await using var session = new CodexAppServerSession(() =>
            [new(Path.Combine(_root, "missing.exe"), "Path"), bundled]);
        await session.RequestAsync("account/rateLimits/read", null, CancellationToken.None);
        Assert.Equal(bundled.Path, session.CurrentCli?.Path);
        Assert.Equal("Bundled", session.CurrentCli?.Source);
        Assert.Equal("codex-cli 1.2.3", session.CurrentCli?.Version);
    }

    [Theory]
    [InlineData(-32601)]
    [InlineData(-32602)]
    public async Task IncompatibleInitializationUsesFallback(int code)
    {
        var installed = Server("installed", "Path", initializeError: code);
        var bundled = Server("bundle", "Bundled");
        await using var session = new CodexAppServerSession(() => [installed, bundled]);
        await session.RequestAsync("account/rateLimits/read", null, CancellationToken.None);
        Assert.Equal("Bundled", session.CurrentCli?.Source);
    }

    [Fact]
    public async Task MissingRateLimitEndpointUsesFallback()
    {
        var installed = Server("installed", "Path", readError: -32601);
        var bundled = Server("bundle", "Bundled");
        await using var session = new CodexAppServerSession(() => [installed, bundled]);
        await session.RequestAsync("account/rateLimits/read", null, CancellationToken.None);
        Assert.Equal(bundled.Path, session.CurrentCli?.Path);
    }

    [Fact]
    public async Task WorkingInstalledCliIsPreferredOverBundle()
    {
        var installed = Server("installed", "Path");
        await using var session = new CodexAppServerSession(() => [installed, Server("bundle", "Bundled")]);
        await session.RequestAsync("account/rateLimits/read", null, CancellationToken.None);
        Assert.Equal(installed.Path, session.CurrentCli?.Path);
    }

    [Fact]
    public async Task AuthenticationFailureDoesNotSwitchCli()
    {
        var installed = Server("installed", "Path", readError: -32000);
        await using var session = new CodexAppServerSession(() => [installed, Server("bundle", "Bundled")]);
        await Assert.ThrowsAsync<CodexRpcException>(() => session.RequestAsync("account/rateLimits/read", null, CancellationToken.None));
        Assert.Equal(installed.Path, session.CurrentCli?.Path);
    }

    [Fact]
    public void FallbackPolicyExcludesAuthenticationNetworkErrorsAndCallerCancellation()
    {
        Assert.True(CodexAppServerSession.CanTryNextExecutable(new Win32Exception(), CancellationToken.None));
        Assert.True(CodexAppServerSession.CanTryNextExecutable(new IOException(), CancellationToken.None));
        Assert.False(CodexAppServerSession.CanTryNextExecutable(new CodexRpcException(-32000, "login required"), CancellationToken.None));
        Assert.False(CodexAppServerSession.CanTryNextExecutable(new HttpRequestException(), CancellationToken.None));
        Assert.False(CodexAppServerSession.CanTryNextExecutable(new IOException(), new CancellationToken(true)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
