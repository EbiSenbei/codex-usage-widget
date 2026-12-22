using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace CodexUsageWidget.Infrastructure.Claude;

// Lets the official CLI renew its own login; the widget never handles the refresh token.
internal static class ClaudeLoginRenewer
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public static async Task RenewAsync(CancellationToken cancellationToken)
    {
        var executable = ClaudeExecutableLocator.Find();
        if (executable is null) return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var process = new Process { StartInfo = CreateStartInfo(executable) };
        try
        {
            if (!process.Start()) return;
        }
        catch (Win32Exception)
        {
            return;
        }

        try
        {
            process.StandardInput.Close();
            // The output is account usage text, so it is drained and discarded.
            await Task.WhenAll(
                process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable)
    {
        // /usage is answered by the CLI itself: it renews an expired login without a model request.
        var info = new ProcessStartInfo(executable,
            ["-p", "/usage", "--safe-mode", "--no-session-persistence", "--strict-mcp-config"])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath()
        };
        // Inherited settings could point the CLI at another account, endpoint, or credential store.
        foreach (var name in info.Environment.Keys.Where(name =>
                     name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            info.Environment.Remove(name);
        }

        return info;
    }
}
