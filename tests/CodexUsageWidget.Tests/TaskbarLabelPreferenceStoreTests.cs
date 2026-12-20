using CodexUsageWidget.Infrastructure.Settings;

namespace CodexUsageWidget.Tests;

public sealed class TaskbarLabelPreferenceStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "CodexUsageWidget.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void DefaultAndSavedPreferenceSurviveRestart()
    {
        var path = Path.Combine(_directory, "topmost.txt");
        var store = new TaskbarLabelPreferenceStore(path);
        Assert.True(store.Load());
        Assert.True(store.TrySave(false));
        Assert.False(new TaskbarLabelPreferenceStore(path).Load());
        Assert.True(store.TrySave(true));
        Assert.True(new TaskbarLabelPreferenceStore(path).Load());
    }

    [Fact]
    public void UnwritablePreferenceReportsFailure()
    {
        Directory.CreateDirectory(_directory);
        Assert.False(new TaskbarLabelPreferenceStore(_directory).TrySave(false));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) { Directory.Delete(_directory, recursive: true); }
    }
}
