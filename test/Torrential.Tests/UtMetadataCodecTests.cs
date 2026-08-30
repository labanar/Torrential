using BencodeNET.Objects;
using BencodeNET.Parsing;
using System.Buffers;
using System.Security.Cryptography;
using Torrential.Peers;
using Torrential.Torrents;

namespace Torrential.Tests;

public class UtMetadataCodecTests
{
    [Fact]
    public void Request_payload_matches_bep9_example()
    {
        //BEP 9: {'msg_type': 0, 'piece': 0} bencodes to d8:msg_typei0e5:piecei0ee
        Assert.Equal("d8:msg_typei0e5:piecei0ee"u8.ToArray(), UtMetadata.CreateRequest(0));
        Assert.Equal("d8:msg_typei0e5:piecei3ee"u8.ToArray(), UtMetadata.CreateRequest(3));
    }

    [Fact]
    public void Data_message_parses_header_and_trailing_piece_bytes()
    {
        //BEP 9: the piece bytes sit AFTER the bencoded dict, not inside it
        var header = "d8:msg_typei1e5:piecei4e10:total_sizei3425ee"u8.ToArray();
        var pieceBytes = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
        var payload = new ReadOnlySequence<byte>([.. header, .. pieceBytes]);

        Assert.True(UtMetadata.TryParse(payload, out var message));
        Assert.Equal(UtMetadataMessageType.Data, message.Type);
        Assert.Equal(4, message.Piece);
        Assert.Equal(3425, message.TotalSize);
        Assert.Equal(pieceBytes, message.Data);
    }

    [Fact]
    public void Reject_message_parses_piece_index()
    {
        var payload = new ReadOnlySequence<byte>("d8:msg_typei2e5:piecei1ee"u8.ToArray());

        Assert.True(UtMetadata.TryParse(payload, out var message));
        Assert.Equal(UtMetadataMessageType.Reject, message.Type);
        Assert.Equal(1, message.Piece);
        Assert.Empty(message.Data);
    }

    [Fact]
    public void Malformed_payload_does_not_parse()
    {
        Assert.False(UtMetadata.TryParse(new ReadOnlySequence<byte>("garbage"u8.ToArray()), out _));
        //missing msg_type
        Assert.False(UtMetadata.TryParse(new ReadOnlySequence<byte>("d5:piecei0ee"u8.ToArray()), out _));
    }

    [Fact]
    public void Info_dictionary_bytes_produce_the_same_metadata_as_the_torrent_file_path()
    {
        var fromFile = TorrentMetadataParser.FromFile("./debian-12.0.0-amd64-netinst.iso.torrent");
        var infoDict = ExtractInfoDictionary("./debian-12.0.0-amd64-netinst.iso.torrent");

        //The blob a peer serves is exactly the bytes whose SHA-1 is the info-hash
        Assert.Equal(fromFile.InfoHash, InfoHash.FromSpan(SHA1.HashData(infoDict)));

        var fromWire = TorrentMetadataParser.FromInfoDictionary(infoDict);

        Assert.Equal(fromFile.InfoHash, fromWire.InfoHash);
        Assert.Equal(fromFile.Name, fromWire.Name);
        Assert.Equal(fromFile.PieceSize, fromWire.PieceSize);
        Assert.Equal(fromFile.TotalSize, fromWire.TotalSize);
        Assert.Equal(fromFile.Files.Count, fromWire.Files.Count);
        Assert.Equal(fromFile.Files.First().Filename, fromWire.Files.First().Filename);
        Assert.Equal(fromFile.PieceHashesConcatenated, fromWire.PieceHashesConcatenated);
    }

    internal static byte[] ExtractInfoDictionary(string torrentPath)
    {
        using var fs = File.OpenRead(torrentPath);
        var dict = new BencodeParser().Parse<BDictionary>(fs);
        return ((BDictionary)dict["info"]).EncodeAsBytes();
    }
}
