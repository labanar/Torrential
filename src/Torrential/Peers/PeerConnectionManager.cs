using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using Torrential.Trackers;

namespace Torrential.Peers;

public sealed class HalfOpenConnectionShakerService(PeerConnectionManager connectionManager, HandshakeService handshakeService, PeerSwarm swarm, ILogger<HalfOpenConnectionShakerService> logger)
    : BackgroundService
{
    private Channel<Task> _connectionTasks = Channel.CreateBounded<Task>(new BoundedChannelOptions(200)
    {
        SingleWriter = true,
        SingleReader = true
    });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var processConnections = ProcessHalfOpenConnections(stoppingToken);
        var processConnectionTasks = ProcessConnectionTasks(stoppingToken);
        await Task.WhenAll(processConnections, processConnectionTasks);
    }

    private async Task ProcessConnectionTasks(CancellationToken stoppingToken)
    {
        await foreach (var task in _connectionTasks.Reader.ReadAllAsync(stoppingToken))
        {
            await task;
        }
    }

    private async Task ProcessHalfOpenConnections(CancellationToken stoppingToken)
    {
        await foreach (var halfOpenConnection in connectionManager.HalfOpenConnections.Reader.ReadAllAsync(stoppingToken))
        {
            logger.LogInformation("Processing half-open connection");
            if (halfOpenConnection.IsOutbound)
            {
                await _connectionTasks.Writer.WriteAsync(ConnectOutbound(halfOpenConnection));
            }
            else
            {
                await _connectionTasks.Writer.WriteAsync(ConnectInbound(halfOpenConnection));
            }

            PeerMetrics.HALF_OPEN_CONNECTIONS_COUNT.Add(-1);
        }
    }

    private async Task ConnectOutbound(HalfOpenConnection halfOpenConnection)
    {
        var connection = halfOpenConnection.Connection;

        try
        {
            //Shoud we just handshake here and call it a day?
            var handshakeCts = new CancellationTokenSource(5_000);
            var response = await handshakeService.HandleOutbound(connection.Writer, connection.Reader, halfOpenConnection.InfoHash!.Value, handshakeCts.Token);

            if (!response.Success)
            {
                await connection.DisposeAsync();
                return;
            }

            connection.SetInfoHash(response.InfoHash);
            connection.SetPeerId(response.PeerId);
            connection.SetExtensions(response.Extensions);
            await swarm.AddToSwarm(connection);
        }
        catch (OperationCanceledException oce)
        {
            logger.LogError(oce, "Handshake timed out, closing connection");
            await connection.DisposeAsync();
            return;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Outbound handshake failed");
            await connection.DisposeAsync();
            return;
        }
    }

    private async Task ConnectInbound(HalfOpenConnection halfOpenConnection)
    {
        var connection = halfOpenConnection.Connection;
        try
        {
            //Shoud we just handshake here and call it a day?
            var handshakeCts = new CancellationTokenSource(5_000);
            var response = await handshakeService.HandleInbound(connection.Writer, connection.Reader, handshakeCts.Token);

            if (!response.Success)
            {
                //You go on a short block list if your handshake fails

                connectionManager.AddToBlockList(connection.PeerInfo);
                logger.LogInformation("Inbound handshake failed - {Ip}", connection.PeerInfo.Ip);
                await connection.DisposeAsync();
                return;
            }

            connection.SetInfoHash(response.InfoHash);
            connection.SetPeerId(response.PeerId);
            connection.SetExtensions(response.Extensions);
            await swarm.AddToSwarm(connection);
        }
        catch (OperationCanceledException oce)
        {
            logger.LogError(oce, "Handshake timed out, closing connection");
            await connection.DisposeAsync();
            return;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Inbound handshake failed");
            await connection.DisposeAsync();
            return;
        }
    }
}

public sealed class PeerConnectionManager(GeoIpService geoService, ILogger<PeerConnectionManager> logger)
{
    public readonly Channel<HalfOpenConnection> HalfOpenConnections = Channel.CreateBounded<HalfOpenConnection>(new BoundedChannelOptions(200)
    {
        SingleReader = true,
        SingleWriter = false
    });

    private ConcurrentDictionary<IPAddress, IPAddress> _blockedIps = [];

    public void AddToBlockList(PeerInfo peerInfo)
    {
        _blockedIps.TryAdd(peerInfo.Ip, peerInfo.Ip);
    }

    public async ValueTask<bool> IsBlockedConnection(IPAddress ip)
    {
        if (_blockedIps.ContainsKey(ip))
        {
            logger.LogInformation("Blocking by connection by {IP}", ip);
            return true;

        }

        var countryCode = await geoService.GetCountryCodeAsync(ip);
        var blocked = countryCode == "CN" || countryCode == "RU";
        if (blocked)
        {
            logger.LogInformation("Blocking by connection by {CountryCode}", countryCode);
        }

        return blocked;
    }

    public async Task QueueInboundConnection(IPeerWireConnection connection)
    {
        PeerMetrics.HALF_OPEN_CONNECTIONS_COUNT.Add(1);


        //Get the IP address of the connection
        if (await IsBlockedConnection(connection.PeerInfo.Ip))
        {
            logger.LogInformation("Blocked connection from {0}", connection.PeerInfo.Ip);
            await connection.DisposeAsync();
            PeerMetrics.HALF_OPEN_CONNECTIONS_COUNT.Add(-1);
            return;
        }


        var halfOpenConnection = HalfOpenConnection.Inbound(connection);
        if (!HalfOpenConnections.Writer.TryWrite(halfOpenConnection))
        {
            logger.LogInformation("Max half open connections reached, closing connection");
            await connection.DisposeAsync();
            PeerMetrics.HALF_OPEN_CONNECTIONS_COUNT.Add(-1);
            return;
        }

        logger.LogInformation("Inbound connection queued successfully");
    }

    public async Task QueueOutboundConnection(IPeerWireConnection connection, InfoHash expectedHash)
    {
        PeerMetrics.HALF_OPEN_CONNECTIONS_COUNT.Add(1);

        if (await IsBlockedConnection(connection.PeerInfo.Ip))
        {
            logger.LogInformation("Blocked connection from {0}", connection.PeerInfo.Ip);
            await connection.DisposeAsync();
            PeerMetrics.HALF_OPEN_CONNECTIONS_COUNT.Add(-1);
            return;
        }

        var halfOpenConnection = HalfOpenConnection.Outbound(connection, expectedHash);
        if (!HalfOpenConnections.Writer.TryWrite(halfOpenConnection))
        {
            logger.LogInformation("Max half open connections reached, closing connection");
            await connection.DisposeAsync();
            PeerMetrics.HALF_OPEN_CONNECTIONS_COUNT.Add(-1);
            return;
        }
        logger.LogInformation("Outbound connection queued successfully");
    }
}



public class HalfOpenConnection
{
    public IPeerWireConnection Connection { get; }
    public bool IsOutbound { get; }
    public InfoHash? InfoHash { get; }

    private HalfOpenConnection(IPeerWireConnection connection, bool isOutbound, InfoHash? expectedHash)
    {
        Connection = connection;
        IsOutbound = isOutbound;
        InfoHash = expectedHash;
    }

    public static HalfOpenConnection Inbound(IPeerWireConnection connection) =>
         new HalfOpenConnection(connection, false, null);

    public static HalfOpenConnection Outbound(IPeerWireConnection connection, InfoHash infoHash) =>
         new HalfOpenConnection(connection, true, infoHash);
}
