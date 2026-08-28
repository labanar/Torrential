using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Text;
using Torrential.Settings;
using Torrential.Vpn;

namespace Torrential.Tests;

/// <summary>
/// Covers the gluetun port-forward poller: it polls the control server for the
/// VPN provider's forwarded port and writes it through to TcpListenerSettings.
/// Failures (unreachable server, auth errors, port 0) must leave the current
/// port untouched.
/// </summary>
public class GluetunPortForwardTests
{
    [Fact]
    public void Options_disabled_when_control_url_missing()
    {
        Assert.False(new GluetunOptions { ControlUrl = null }.Enabled);
        Assert.False(new GluetunOptions { ControlUrl = "" }.Enabled);
        Assert.False(new GluetunOptions { ControlUrl = "   " }.Enabled);
        Assert.True(new GluetunOptions { ControlUrl = "http://127.0.0.1:8000" }.Enabled);
    }

    [Fact]
    public async Task Applies_forwarded_port_when_it_differs()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        try
        {
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = 6881 });
            var poller = CreatePoller(settingsManager, Json("""{"port":51820}"""), out _);

            var success = await poller.PollOnceAsync(CancellationToken.None);

            Assert.True(success);
            var settings = await settingsManager.GetTcpListenerSettings();
            Assert.Equal(51820, settings.Port);
            Assert.True(settings.Enabled);
        }
        finally
        {
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task Keeps_current_port_when_forwarded_port_is_zero()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        try
        {
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = 6881 });
            var poller = CreatePoller(settingsManager, Json("""{"port":0}"""), out _);

            var success = await poller.PollOnceAsync(CancellationToken.None);

            Assert.False(success);
            Assert.Equal(6881, (await settingsManager.GetTcpListenerSettings()).Port);
        }
        finally
        {
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task Succeeds_without_saving_when_port_unchanged()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        try
        {
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = 51820 });
            var saves = 0;
            settingsManager.TcpListenerSettingsChanged += () => saves++;
            var poller = CreatePoller(settingsManager, Json("""{"port":51820}"""), out _);

            var success = await poller.PollOnceAsync(CancellationToken.None);

            Assert.True(success);
            Assert.Equal(0, saves);
        }
        finally
        {
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task Keeps_current_port_on_control_server_error()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        try
        {
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = 6881 });
            var poller = CreatePoller(settingsManager, new HttpResponseMessage(HttpStatusCode.Unauthorized), out _);

            var success = await poller.PollOnceAsync(CancellationToken.None);

            Assert.False(success);
            Assert.Equal(6881, (await settingsManager.GetTcpListenerSettings()).Port);
        }
        finally
        {
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task Keeps_current_port_when_control_server_unreachable()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        try
        {
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = 6881 });
            var handler = new ThrowingHandler();
            var options = new GluetunOptions { ControlUrl = "http://127.0.0.1:8000", ApiKey = null };
            var poller = new GluetunPortForwardPoller(new HttpClient(handler), options, settingsManager, NullLogger.Instance);

            var success = await poller.PollOnceAsync(CancellationToken.None);

            Assert.False(success);
            Assert.Equal(6881, (await settingsManager.GetTcpListenerSettings()).Port);
        }
        finally
        {
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task Sends_api_key_header_and_targets_portforward_route()
    {
        var (settingsManager, provider, tempRoot) = await CreateSettingsManager();
        try
        {
            await settingsManager.SaveTcpListenerSettings(new() { Enabled = true, Port = 6881 });
            var poller = CreatePoller(settingsManager, Json("""{"port":51820}"""), out var handler, apiKey: "secret123");

            await poller.PollOnceAsync(CancellationToken.None);

            var request = Assert.Single(handler.Requests);
            Assert.Equal("http://127.0.0.1:8000/v1/portforward", request.RequestUri!.ToString());
            Assert.Equal("secret123", Assert.Single(request.Headers.GetValues("X-API-Key")));
        }
        finally
        {
            await provider.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    private static GluetunPortForwardPoller CreatePoller(SettingsManager settingsManager, HttpResponseMessage response, out RecordingHandler handler, string? apiKey = null)
    {
        handler = new RecordingHandler(response);
        var options = new GluetunOptions { ControlUrl = "http://127.0.0.1:8000", ApiKey = apiKey };
        return new GluetunPortForwardPoller(new HttpClient(handler), options, settingsManager, NullLogger.Instance);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class RecordingHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(response);
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("connection refused");
    }

    private static async Task<(SettingsManager, ServiceProvider, string)> CreateSettingsManager()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"torrential-gluetun-{Guid.NewGuid():N}");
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

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
