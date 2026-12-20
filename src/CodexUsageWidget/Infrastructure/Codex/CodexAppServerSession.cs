using System.Text.Json;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CodexUsageWidget.Application;

namespace CodexUsageWidget.Infrastructure.Codex;

public sealed class CodexAppServerSession : ICodexAppServerSession, ICodexCliStatus
{
    private readonly Func<IReadOnlyList<CodexExecutable>> _findCandidates;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private JsonRpcConnection? _connection;
    private bool _disposed;

    public CodexAppServerSession() : this(CodexExecutableLocator.FindCandidates) { }

    internal CodexAppServerSession(Func<IReadOnlyList<CodexExecutable>> findCandidates) =>
        _findCandidates = findCandidates;

    public CodexCliInfo? CurrentCli { get; private set; }
    public event EventHandler? CliChanged;

    public event EventHandler<string>? NotificationReceived;

    public event EventHandler<string>? DiagnosticMessage;

    public async Task<JsonElement> RequestAsync(
        string method,
        object? parameters,
        CancellationToken cancellationToken)
    {
        var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.RequestAsync(method, parameters, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonRpcConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_connection is { IsRunning: true } activeConnection)
        {
            return activeConnection;
        }

        await _startLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connection is { IsRunning: true } connectionStartedByAnotherRequest)
            {
                return connectionStartedByAnotherRequest;
            }

            await DisposeConnectionAsync().ConfigureAwait(false);
            CurrentCli = null;
            CliChanged?.Invoke(this, EventArgs.Empty);
            var candidates = _findCandidates();
            // Bound startup to the preferred installed CLI and its bundled fallback.
            if (candidates.Any(item => item.Source == "Bundled"))
                candidates = candidates.Where((item, index) => index == 0 || item.Source == "Bundled").ToArray();
            for (var index = 0; index < candidates.Count; index++)
            {
                var executable = candidates[index];
                var connection = CreateConnection();
                var initialized = false;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    connection.Start(executable.Path);
                    using var startupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    startupTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await InitializeAsync(connection, startupTimeout.Token).ConfigureAwait(false);
                    initialized = true;
                    // Check only endpoint availability. Authentication/service errors belong to
                    // the normal usage read and must not cause an executable switch.
                    try
                    {
                        await connection.RequestAsync("account/rateLimits/read", null, startupTimeout.Token)
                            .ConfigureAwait(false);
                    }
                    catch (CodexRpcException ex) when (ex.Code != -32601)
                    {
                    }
                    var version = await ReadVersionAsync(executable.Path, cancellationToken).ConfigureAwait(false);
                    _connection = connection;
                    CurrentCli = new(executable.Path, version, executable.Source);
                    DiagnosticMessage?.Invoke(this, $"Codex CLI selected: {executable.Source}; {version}; {executable.Path}");
                    CliChanged?.Invoke(this, EventArgs.Empty);
                    return connection;
                }
                catch (Exception ex) when (index + 1 < candidates.Count &&
                                           (!initialized || ex is CodexRpcException { Code: -32601 }) &&
                                           CanTryNextExecutable(ex, cancellationToken))
                {
                    Unsubscribe(connection);
                    await connection.DisposeAsync().ConfigureAwait(false);
                    DiagnosticMessage?.Invoke(this,
                        $"Codex CLI startup failed ({executable.Source}); trying the next candidate. {ex.Message}");
                }
                catch
                {
                    Unsubscribe(connection);
                    await connection.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            throw new FileNotFoundException("Codex CLI was not found.");
        }
        finally
        {
            _startLock.Release();
        }
    }

    internal static bool CanTryNextExecutable(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && exception is
            (Win32Exception or IOException or OperationCanceledException or
             CodexRpcException { Code: -32601 or -32602 });

    private static async Task<string> ReadVersionAsync(string path, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = CodexProcessStartInfoFactory.Create(path, "--version") };
        try
        {
            if (!process.Start()) return string.Empty;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var version = (await output.ConfigureAwait(false)).Trim();
            await errors.ConfigureAwait(false);
            return process.ExitCode == 0 && version.Length <= 160 ? version : string.Empty;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or OperationCanceledException)
        {
            return string.Empty;
        }
        finally
        {
            try { if (process.Id != 0 && !process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
    }

    private JsonRpcConnection CreateConnection()
    {
        var connection = new JsonRpcConnection();
        connection.NotificationReceived += ConnectionOnNotificationReceived;
        connection.DiagnosticMessage += ConnectionOnDiagnosticMessage;
        return connection;
    }

    private static async Task InitializeAsync(
        JsonRpcConnection connection,
        CancellationToken cancellationToken)
    {
        await connection.RequestAsync(
                "initialize",
                new
                {
                    clientInfo = new
                    {
                        name = "codex_usage_widget",
                        title = "Codex Usage Widget",
                        version = typeof(CodexAppServerSession).Assembly
                            .GetName()
                            .Version?
                            .ToString(3) ?? "unknown"
                    },
                    capabilities = new
                    {
                        experimentalApi = true,
                        optOutNotificationMethods = Array.Empty<string>()
                    }
                },
                cancellationToken)
            .ConfigureAwait(false);

        await connection.NotifyAsync("initialized", new { }, cancellationToken).ConfigureAwait(false);
    }

    private void ConnectionOnNotificationReceived(object? sender, string method) =>
        NotificationReceived?.Invoke(this, method);

    private void ConnectionOnDiagnosticMessage(object? sender, string message) =>
        DiagnosticMessage?.Invoke(this, message);

    private async Task DisposeConnectionAsync()
    {
        if (_connection is null)
        {
            return;
        }

        var connection = _connection;
        _connection = null;
        Unsubscribe(connection);
        await connection.DisposeAsync().ConfigureAwait(false);
    }

    private void Unsubscribe(JsonRpcConnection connection)
    {
        connection.NotificationReceived -= ConnectionOnNotificationReceived;
        connection.DiagnosticMessage -= ConnectionOnDiagnosticMessage;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _startLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeConnectionAsync().ConfigureAwait(false);
        }
        finally
        {
            _startLock.Release();
            _startLock.Dispose();
        }
    }
}
