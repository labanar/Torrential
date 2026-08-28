using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Sockets;
using Torrential.Settings;
using Torrential.Utilities;

namespace Torrential.Peers;

public sealed class TcpPeerListenerBackgroundService(
    PeerConnectionManager connectionManager,
    SettingsManager settingsManager,
    ILogger<IPeerWireConnection> pwcLogger,
    ILogger<TcpPeerListenerBackgroundService> logger)
    : BackgroundService
{
    private CancellationTokenSource _settingsChangedCts = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settingsManager.TcpListenerSettingsChanged += OnTcpListenerSettingsChanged;
        try
        {
            await AcceptConnections(stoppingToken);
        }
        finally
        {
            settingsManager.TcpListenerSettingsChanged -= OnTcpListenerSettingsChanged;
        }
    }

    private void OnTcpListenerSettingsChanged()
    {
        // Swap first so a loop iteration that starts after this save observes a
        // fresh token, then cancel the old one to wake a pending accept/delay.
        var previous = Interlocked.Exchange(ref _settingsChangedCts, new CancellationTokenSource());
        previous.Cancel();
    }

    private async Task AcceptConnections(CancellationToken stoppingToken)
    {
        TcpListener? tcpListener = null;
        int? port = null;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // Capture the change token before reading settings: a save that
                // lands in between cancels the captured token, so at worst we
                // get one spurious wakeup and re-read.
                var settingsChangedToken = Volatile.Read(ref _settingsChangedCts).Token;
                using var wakeup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, settingsChangedToken);

                var tcpSettings = await settingsManager.GetTcpListenerSettings();
                if (!tcpSettings.Enabled)
                {
                    if (tcpListener != null)
                    {
                        tcpListener.Dispose();
                        tcpListener = null;
                        port = null;
                        logger.LogInformation("TCP Listener stopped (disabled in settings)");
                    }

                    try
                    {
                        await Task.Delay(1000, wakeup.Token);
                    }
                    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                    {
                    }

                    continue;
                }

                if (tcpListener == null || tcpSettings.Port != port)
                {
                    tcpListener?.Dispose();
                    tcpListener = new TcpListener(IPAddress.Any, tcpSettings.Port);
                    tcpListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    tcpListener.Start();
                    port = tcpSettings.Port;
                    logger.LogInformation("TCP Listener started on {Port}", port);
                }

                try
                {
                    var socket = await tcpListener.AcceptSocketAsync(wakeup.Token);

                    if (await connectionManager.IsBlockedConnection(socket.GetPeerInfo().Ip))
                    {
                        logger.LogInformation("Disposing blocked connection");
                        socket.Dispose();
                        continue;
                    }

                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    if (!socket.Connected)
                    {
                        socket.Dispose();
                        continue;
                    }

                    var connection = new PeerWireSocketConnection(socket, pwcLogger);
                    await connectionManager.QueueInboundConnection(connection);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Shutting down — not an accept error.
                    break;
                }
                catch (OperationCanceledException)
                {
                    // Settings changed — loop around and re-read them.
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error accepting connection");
                }
            }
        }
        finally
        {
            tcpListener?.Dispose();
        }
    }
}
