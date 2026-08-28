using Torrential.Peers;
using Torrential.Trackers.Udp;

namespace Torrential.Tests;

/// <summary>
/// Regression tests for the UDP announce packet. The announce previously sent
/// port 0 (the 2-byte port write silently failed), so peers discovered via UDP
/// trackers could never connect in.
/// </summary>
public class UdpAnnouncePacketTests
{
    [Fact]
    public void Announce_packet_carries_listen_port_big_endian()
    {
        var infoHash = InfoHash.FromHexString("aabbccddeeff00112233445566778899aabbccdd");
        var peerId = new PeerService().Self.Id;

        Span<byte> buffer = stackalloc byte[98];
        UdpTrackerClient.WriteAnnouncePacket(
            buffer,
            connectionId: 0x1122334455667788,
            infoHash: infoHash,
            peerId: peerId,
            downloaded: 0,
            left: 0,
            uploaded: 0,
            @event: 2,
            key: 0,
            numWant: 50,
            port: 51413);

        // BEP 15: port lives in the final two bytes (offset 96), big-endian. 51413 = 0xC8D5.
        Assert.Equal(0xC8, buffer[96]);
        Assert.Equal(0xD5, buffer[97]);
    }

    [Fact]
    public void Announce_packet_port_is_not_zero_for_high_ports()
    {
        var infoHash = InfoHash.FromHexString("aabbccddeeff00112233445566778899aabbccdd");
        var peerId = new PeerService().Self.Id;

        Span<byte> buffer = stackalloc byte[98];
        UdpTrackerClient.WriteAnnouncePacket(
            buffer,
            connectionId: 1,
            infoHash: infoHash,
            peerId: peerId,
            downloaded: 0,
            left: 0,
            uploaded: 0,
            @event: 2,
            key: 0,
            numWant: 50,
            port: 65535);

        Assert.Equal(0xFF, buffer[96]);
        Assert.Equal(0xFF, buffer[97]);
    }
}
