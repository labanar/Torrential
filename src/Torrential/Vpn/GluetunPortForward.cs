using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using Torrential.Settings;

namespace Torrential.Vpn;

/// <summary>
/// Container plumbing for the gluetun VPN sidecar (docker-compose.vpn.yml).
/// Presence of GLUETUN_CONTROL_URL enables the port-forward poller; absent
/// means the feature is entirely off.
/// </summary>
public sealed record GluetunOptions
{
    public string? ControlUrl { get; init; }
    public string? ApiKey { get; init; }

    public bool Enabled => !string.IsNullOrWhiteSpace(ControlUrl);

    public static GluetunOptions FromEnvironment() => new()
    {
        ControlUrl = Environment.GetEnvironmentVariable("GLUETUN_CONTROL_URL"),
        ApiKey = Environment.GetEnvironmentVariable("GLUETUN_API_KEY")
    };
}

/// <summary>
/// Polls gluetun's control server for the VPN provider's forwarded inbound
/// port and writes it through to TcpListenerSettings, where the existing
/// settings→listener→announce flow picks it up.
/// </summary>
public sealed class GluetunPortForwardPoller(
    HttpClient httpClient,
    GluetunOptions options,
    SettingsManager settingsManager,
    ILogger logger)
{
    /// <summary>
    /// Returns true when gluetun reported a valid non-zero forwarded port
    /// (whether or not it differed from the current one).
    /// </summary>
    public async Task<bool> PollOnceAsync(CancellationToken cancellationToken)
    {
        int port;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.ControlUrl!.TrimEnd('/')}/v1/portforward");
            if (!string.IsNullOrEmpty(options.ApiKey))
                request.Headers.Add("X-API-Key", options.ApiKey);

            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Gluetun port-forward request failed with status {StatusCode} — keeping current listen port", (int)response.StatusCode);
                return false;
            }

            var payload = await response.Content.ReadFromJsonAsync<PortForwardResponse>(cancellationToken);
            port = payload?.Port ?? 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to reach gluetun control server — keeping current listen port");
            return false;
        }

        if (port <= 0 || port > 65535)
        {
            logger.LogWarning("Gluetun reported no forwarded port (port {Port}) — keeping current listen port", port);
            return false;
        }

        var settings = await settingsManager.GetTcpListenerSettings();
        if (settings.Port == port)
            return true;

        await settingsManager.SaveTcpListenerSettings(settings with { Port = port });
        logger.LogInformation("Applied VPN forwarded port {Port} to TCP listener settings (was {PreviousPort})", port, settings.Port);
        return true;
    }

    internal sealed record PortForwardResponse(int Port);
}

/// <summary>
/// Hosted wrapper: fixed ~30 s interval with an immediate first poll; failures
/// back off exponentially (capped) and never affect app health.
/// </summary>
public sealed class GluetunPortForwardService(
    GluetunOptions options,
    IHttpClientFactory httpClientFactory,
    SettingsManager settingsManager,
    ILogger<GluetunPortForwardService> logger)
    : BackgroundService
{
    public const string HttpClientName = "GluetunControlServer";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Gluetun port-forward poller disabled (GLUETUN_CONTROL_URL not set)");
            return;
        }

        logger.LogInformation("Gluetun port-forward poller started, polling {ControlUrl}", options.ControlUrl);
        var poller = new GluetunPortForwardPoller(httpClientFactory.CreateClient(HttpClientName), options, settingsManager, logger);

        var delay = PollInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var success = await poller.PollOnceAsync(stoppingToken);
                delay = success
                    ? PollInterval
                    : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxBackoff.Ticks));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unexpected error polling gluetun for forwarded port");
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxBackoff.Ticks));
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
