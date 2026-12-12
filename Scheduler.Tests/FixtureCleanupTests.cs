using Xunit;

namespace Scheduler.Tests;

public sealed class FixtureCleanupTests
{
    [Fact]
    public void c5c_NoSharedParent()
    {
        using var host = new JobsApiIntegrationFixture();
        var parent = Directory.GetParent(Directory.GetCurrentDirectory());
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), parent!.FullName,
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void c5a_HostRemovesDatabaseDirectory()
    {
        var original = Directory.GetCurrentDirectory();
        string path;
        using (var host = new JobsApiIntegrationFixture())
        {
            path = Directory.GetCurrentDirectory();
            Assert.NotEqual(original, path);
            Assert.True(File.Exists(Path.Combine(path, "quartz.db")));
        }

        Assert.Equal(original, Directory.GetCurrentDirectory());
        Assert.False(Directory.Exists(path), path);
    }
}
