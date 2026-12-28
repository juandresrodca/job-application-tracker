using FluentAssertions;
using Xunit;
using System.IO;
using JobTracker.Application.Services;

namespace JobTracker.Tests.Services;

public class SettingsServiceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("TrackerSettings-").FullName;

    [Fact]
    public void Save_And_Load_Roundtrips_ObsidianVaultPath()
    {
        var svc = new SettingsService(_directory);
        svc.ObsidianVaultPath = @"C:\TestVault";
        svc.MarketBoards = "monzo, stripe";
        svc.Save();

        var svc2 = new SettingsService(_directory);
        svc2.Load();

        svc2.MarketBoards.Should().Be("monzo, stripe");
        svc2.ObsidianVaultPath.Should().Be(@"C:\TestVault");
    }

    [Fact]
    public void Load_WithCorruptFile_DoesNotThrow_AndUsesDefaults()
    {
        File.WriteAllText(Path.Combine(_directory, "settings.json"), "{ invalid");
        new SettingsService(_directory).ObsidianVaultPath.Should().BeNull();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
