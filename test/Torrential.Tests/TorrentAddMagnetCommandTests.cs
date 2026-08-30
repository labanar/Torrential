using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Torrential.Commands;
using Torrential.Peers;
using Torrential.Settings;
using Torrential.Torrents;

namespace Torrential.Tests;

public class TorrentAddMagnetCommandTests : IAsyncLifetime
{
    private const string HexHash = "0123456789abcdef0123456789abcdef01234567";
    private const string ValidMagnet = $"magnet:?xt=urn:btih:{HexHash}&dn=pending&tr=udp%3A%2F%2Ft.example%3A6969";

    private string _tempRoot = null!;
    private ServiceProvider _provider = null!;
    private IServiceScope _scope = null!;
    private FakeMagnetFetcher _fetcher = null!;

    public async Task InitializeAsync()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "torrential-magnet-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddDbContext<TorrentialDb>(options => options.UseSqlite($"Data Source={Path.Combine(_tempRoot, "test.db")}"));
        _provider = services.BuildServiceProvider();

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
            await db.Database.EnsureCreatedAsync();
        }

        _scope = _provider.CreateScope();
        _fetcher = new FakeMagnetFetcher();
    }

    public async Task DisposeAsync()
    {
        _scope.Dispose();
        await _provider.DisposeAsync();
        try
        {
            Directory.Delete(_tempRoot, true);
        }
        catch
        {
        }
    }

    private TorrentAddMagnetCommandHandler Handler()
    {
        var db = _scope.ServiceProvider.GetRequiredService<TorrentialDb>();
        var settingsManager = new SettingsManager(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _provider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>());
        return new TorrentAddMagnetCommandHandler(db, settingsManager, new TorrentEventBus(), _fetcher);
    }

    private TorrentialDb Db() => _scope.ServiceProvider.GetRequiredService<TorrentialDb>();

    [Fact]
    public async Task Valid_magnet_persists_a_pending_row_and_starts_the_fetch()
    {
        var response = await Handler().Execute(new() { MagnetUri = ValidMagnet });

        Assert.True(response.Success);
        Assert.Equal(InfoHash.FromHexString(HexHash), response.InfoHash);
        Assert.Equal("pending", response.Name);

        var row = await Db().Torrents.AsNoTracking().SingleAsync();
        Assert.Equal(HexHash, row.InfoHash, ignoreCase: true);
        Assert.Equal(TorrentStatus.FetchingMetadata, row.Status);
        Assert.Equal(ValidMagnet, row.MagnetUri);

        var started = Assert.Single(_fetcher.Started);
        Assert.Equal(InfoHash.FromHexString(HexHash), started.InfoHash);
    }

    [Fact]
    public async Task Malformed_magnet_is_rejected_synchronously_and_persists_nothing()
    {
        var response = await Handler().Execute(new() { MagnetUri = "not a magnet at all" });

        Assert.False(response.Success);
        Assert.Equal(TorrentAddError.InvalidMagnet, response.Error);
        Assert.NotNull(response.ErrorMessage);
        Assert.Empty(await Db().Torrents.AsNoTracking().ToListAsync());
        Assert.Empty(_fetcher.Started);
    }

    [Fact]
    public async Task V2_only_magnet_gets_its_own_error()
    {
        var response = await Handler().Execute(new()
        {
            MagnetUri = "magnet:?xt=urn:btmh:1220cafebabecafebabecafebabecafebabecafebabecafebabecafebabecafebabe&tr=udp%3A%2F%2Ft.example%3A80"
        });

        Assert.False(response.Success);
        Assert.Equal(TorrentAddError.UnsupportedMagnet, response.Error);
        Assert.Empty(await Db().Torrents.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Source_less_magnet_is_rejected_because_it_can_never_resolve()
    {
        var response = await Handler().Execute(new() { MagnetUri = $"magnet:?xt=urn:btih:{HexHash}&dn=nosources" });

        Assert.False(response.Success);
        Assert.Equal(TorrentAddError.NoPeerSources, response.Error);
        Assert.Empty(await Db().Torrents.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Duplicate_magnet_add_reports_already_added_and_touches_nothing()
    {
        var first = await Handler().Execute(new() { MagnetUri = ValidMagnet });
        Assert.True(first.Success);

        var second = await Handler().Execute(new() { MagnetUri = ValidMagnet });

        Assert.False(second.Success);
        Assert.Equal(TorrentAddError.AlreadyAdded, second.Error);
        Assert.Single(await Db().Torrents.AsNoTracking().ToListAsync());
        Assert.Single(_fetcher.Started);
    }

    [Fact]
    public async Task Magnet_matching_an_existing_torrent_row_is_a_duplicate_too()
    {
        var db = Db();
        await db.AddAsync(new TorrentConfiguration
        {
            //Rows are always keyed by InfoHash.AsString() (uppercase hex) in production paths
            InfoHash = InfoHash.FromHexString(HexHash).AsString(),
            DownloadPath = "x",
            CompletedPath = "y",
            Status = TorrentStatus.Running,
            DateAdded = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        var response = await Handler().Execute(new() { MagnetUri = ValidMagnet });

        Assert.False(response.Success);
        Assert.Equal(TorrentAddError.AlreadyAdded, response.Error);
        Assert.Empty(_fetcher.Started);
    }

    [Fact]
    public async Task Torrent_file_add_of_an_existing_info_hash_fails_without_clobbering()
    {
        //Regression for the pre-existing bug: /torrents/add silently overwrote the existing
        //torrent's .metadata/.fileselection files and swallowed the PK exception.
        var meta = TorrentMetadataParser.FromFile("./debian-12.0.0-amd64-netinst.iso.torrent");
        var db = Db();
        await db.AddAsync(new TorrentConfiguration
        {
            InfoHash = meta.InfoHash.AsString(),
            DownloadPath = "x",
            CompletedPath = "y",
            Status = TorrentStatus.Running,
            DateAdded = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        //The guard fires before any dependency is touched, so none are needed for this path
        var handler = new TorrentAddCommandHandler(db, null!, null!, null!, null!, null!);
        var response = await handler.Execute(new()
        {
            Metadata = meta,
            DownloadPath = "",
            CompletedPath = ""
        });

        Assert.False(response.Success);
        Assert.Equal(TorrentAddError.AlreadyAdded, response.Error);
        Assert.Single(await Db().Torrents.AsNoTracking().ToListAsync());
    }

    private sealed class FakeMagnetFetcher : IMagnetMetadataFetcher
    {
        public List<MagnetLink> Started { get; } = [];
        public List<InfoHash> Stopped { get; } = [];

        public ValueTask<bool> StartFetching(MagnetLink magnet)
        {
            Started.Add(magnet);
            return ValueTask.FromResult(true);
        }

        public ValueTask<bool> StopFetching(InfoHash infoHash)
        {
            Stopped.Add(infoHash);
            return ValueTask.FromResult(false);
        }

        public bool IsFetching(InfoHash infoHash) => Started.Any(m => m.InfoHash == infoHash) && !Stopped.Contains(infoHash);

        public IReadOnlyCollection<PeerWireClient> GetPeers(InfoHash infoHash) => Array.Empty<PeerWireClient>();
    }
}
