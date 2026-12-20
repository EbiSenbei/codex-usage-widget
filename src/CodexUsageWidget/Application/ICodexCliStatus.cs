namespace CodexUsageWidget.Application;

public sealed record CodexCliInfo(string Path, string Version, string Source);

public interface ICodexCliStatus
{
    CodexCliInfo? CurrentCli { get; }
    event EventHandler? CliChanged;
}
