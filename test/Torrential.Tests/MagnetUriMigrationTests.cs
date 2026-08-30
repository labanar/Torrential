using Microsoft.EntityFrameworkCore;

namespace Torrential.Tests;

/// <summary>
/// The AddMagnetUri migration was written by hand (the dotnet-ef tool doesn't match the
/// project's EF version), so prove the full migration chain applies to a fresh database
/// and the new column round-trips.
/// </summary>
public class MagnetUriMigrationTests
{
    [Fact]
    public async Task Migration_chain_applies_and_magnet_uri_round_trips()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), "torrential-magnet-tests", $"{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var options = new DbContextOptionsBuilder<TorrentialDb>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

        try
        {
            await using (var db = new TorrentialDb(options))
            {
                await db.Database.MigrateAsync();

                await db.AddAsync(new TorrentConfiguration
                {
                    InfoHash = InfoHash.FromHexString("0123456789abcdef0123456789abcdef01234567").AsString(),
                    DownloadPath = "d",
                    CompletedPath = "c",
                    Status = TorrentStatus.FetchingMetadata,
                    MagnetUri = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567",
                    DateAdded = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync();
            }

            await using (var db = new TorrentialDb(options))
            {
                var row = await db.Torrents.AsNoTracking().SingleAsync();
                Assert.Equal(TorrentStatus.FetchingMetadata, row.Status);
                Assert.StartsWith("magnet:?xt=urn:btih:", row.MagnetUri);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                File.Delete(dbPath);
            }
            catch
            {
            }
        }
    }
}
