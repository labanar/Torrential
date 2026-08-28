using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Sockets;
using Torrential.Peers;
using Torrential.Settings;

namespace Torrential.Tests;

/// <summary>
/// Covers the settings-change wakeup for the TCP peer listener: saving
/// TcpListenerSettings must rebind the listener immediately (no restart, no
/// waiting for the next inbound connection) and must wake a listener that was
/// started disabled.
/// </summary>
public class TcpListenerRebindTests
{
    [Fact]
    public async Task Save_tcp_listener_settings_raises_change_event()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        try
        {
            var raised = 0;
            settingsManager.TcpListenerSettingsChanged += () => Interlocked.Increment(ref raised);

            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = 16881 });

            Assert.Equal(1, raised);
        }
        finally
        {
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task Listener_rebinds_to_new_port_on_settings_save()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        var service = CreateListenerService(settingsManager);
        try
        {
            var portA = GetFreePort();
            var portB = GetFreePort();
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = portA });

            await service.StartAsync(CancellationToken.None);
            Assert.True(await WaitForListening(portA), $"listener never accepted on initial port {portA}");

            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = portB });
            Assert.True(await WaitForListening(portB), $"listener did not rebind to new port {portB}");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task Listener_wakes_when_enabled_after_start()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        var service = CreateListenerService(settingsManager);
        try
        {
            var port = GetFreePort();
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = false, Port = port });

            await service.StartAsync(CancellationToken.None);
            await Task.Delay(500);
            Assert.False(await WaitForListening(port, TimeSpan.FromMilliseconds(500)), "listener accepted while disabled");

            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = port });
            Assert.True(await WaitForListening(port), "listener did not wake after being enabled");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    private static TcpPeerListenerBackgroundService CreateListenerService(SettingsManager settingsManager)
    {
        var connectionManager = new PeerConnectionManager(
            new GeoIpService(NullLogger<GeoIpService>.Instance),
            NullLogger<PeerConnectionManager>.Instance);

        return new TcpPeerListenerBackgroundService(
            connectionManager,
            settingsManager,
            NullLogger<IPeerWireConnection>.Instance,
            NullLogger<TcpPeerListenerBackgroundService>.Instance);
    }

    private static async Task<(SettingsManager, ServiceProvider, string)> CreateSettingsManager()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"torrential-tcplistener-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddDbContext<TorrentialDb>(options => options.UseSqlite($"Data Source={Path.Combine(tempRoot, "settings.db")}"));
        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
            await db.Database.EnsureCreatedAsync();
        }

        var settingsManager = new SettingsManager(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IMemoryCache>());

        return (settingsManager, provider, tempRoot);
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<bool> WaitForListening(int port, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(TimeSpan.FromMilliseconds(250));
                return true;
            }
            catch
            {
                await Task.Delay(100);
            }
        }

        return false;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
