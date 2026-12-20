namespace CodexUsageWidget.Infrastructure.Codex;

internal sealed class CodexRpcException(int code, string message) : InvalidOperationException(message)
{
    public int Code { get; } = code;
}
