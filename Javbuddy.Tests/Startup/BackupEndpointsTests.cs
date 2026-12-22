using System.Net;
using Javbuddy.Services.Backups;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>GET /downloads/backups/{fileName} on the real app, over the factory's own temp backup folder.</summary>
public sealed class BackupEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    [Fact]
    public async Task ABackup_DownloadsAsAZip()
    {
        using var client = factory.CreateClient();
        // Backups are SQLite or Postgres dumps; either way the download is the zip in the backup folder.
        using var scope = factory.Services.CreateScope();
        var backup = await scope.ServiceProvider.GetRequiredService<IBackupService>().CreateAsync(BackupKind.Manual);

        using var response = await client.GetAsync($"/downloads/backups/{backup.FileName}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(backup.SizeBytes, (await response.Content.ReadAsByteArrayAsync()).LongLength);
    }

    [Theory]
    [InlineData("..%2Fx")]
    [InlineData("..%2Fjavbuddy.db")]
    [InlineData("..%5Cjavbuddy.db")]
    [InlineData("%2Fetc%2Fpasswd")]
    [InlineData("javbuddy_manual_v1.0.0_2026.01.01_00.00.00.zip")]
    public async Task ANameThatIsNotABackupInTheFolder_Is404(string fileName)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/downloads/backups/{fileName}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AnotherFileInTheBackupFolder_Is404()
    {
        using var client = factory.CreateClient();
        var folder = factory.Services.GetRequiredService<BackupLocation>().Folder;
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.zip"), "not a backup");

        using var response = await client.GetAsync("/downloads/backups/notes.zip");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
