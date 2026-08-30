using BencodeNET.Objects;
using BencodeNET.Parsing;
using BencodeNET.Torrents;
using System.Security.Cryptography;

namespace Torrential.Torrents;

public static class TorrentMetadataParser
{
    public static TorrentMetadata FromFile(string fileName)
    {
        using var fs = File.OpenRead(fileName);
        return FromStream(fs);
    }

    /// <summary>
    /// Builds metadata from a raw info dictionary fetched via metadata exchange (BEP 9).
    /// Wraps the exact received bytes in a minimal torrent envelope so the result — including
    /// the info-hash, computed over the original bytes — matches what the .torrent-file path yields.
    /// </summary>
    public static TorrentMetadata FromInfoDictionary(ReadOnlySpan<byte> infoDictionary)
    {
        using var ms = new MemoryStream(7 + infoDictionary.Length + 1);
        ms.Write("d4:info"u8);
        ms.Write(infoDictionary);
        ms.Write("e"u8);
        ms.Position = 0;
        var metadata = FromStream(ms);

        //BEP 3: keep the exact received bytes for serving — never a re-encode
        metadata.InfoDictionary = infoDictionary.ToArray();
        return metadata;
    }

    public static TorrentMetadata FromStream(Stream fs)
    {
        // Ensure we have a seekable stream - buffer non-seekable streams (e.g. network streams)
        if (!fs.CanSeek)
        {
            var buffer = new MemoryStream();
            fs.CopyTo(buffer);
            buffer.Position = 0;
            return FromStream(buffer);
        }

        var parser = new BencodeParser();
        var torrent = parser.Parse<Torrent>(fs);
        fs.Seek(0, SeekOrigin.Begin);

        var files = Array.Empty<TorrentMetadataFile>();
        if (torrent.Files != null)
        {
            var startByte = 0L;
            files = new TorrentMetadataFile[torrent.Files.Count];
            for (var i = 0; i < torrent.Files.Count; i++)
            {
                files[i] = new TorrentMetadataFile
                {
                    Id = i,
                    Filename = torrent.Files[i].FullPath,
                    FileSize = torrent.Files[i].FileSize,
                    FileStartByte = startByte,
                    IsSelected = true,
                };
                startByte += torrent.Files[i].FileSize;
            }
        }
        else if (torrent.File != null)
        {
            files =
            [
                new TorrentMetadataFile
                {
                    Id = 0,
                    FileStartByte = 0,
                    Filename = torrent.File.FileName,
                    FileSize = torrent.TotalSize,
                    IsSelected = true,
                }
            ];
        }
        else
        {
            throw new ArgumentException("Torrent must include one of File or Files");
        }

        var torrentDicitonary = parser.Parse<BDictionary>(fs);

        //Capture the info dictionary for serving metadata exchange (BEP 9). Re-encoding only
        //reproduces the original bytes for canonical bencode, so verify against the info-hash
        //and withhold serving (null) rather than ever serving bytes that don't hash right.
        byte[]? infoDictionary = null;
        if (torrentDicitonary.Get<BDictionary>("info") is { } infoDict)
        {
            var infoBytes = infoDict.EncodeAsBytes();
            if (SHA1.HashData(infoBytes).AsSpan().SequenceEqual(torrent.OriginalInfoHashBytes))
                infoDictionary = infoBytes;
        }

        var urlList = Array.Empty<string>();
        if (torrentDicitonary.TryGetValue("url-list", out var bObject))
        {
            urlList = bObject switch
            {
                BList bUrlList => bUrlList?.Select(x => x?.ToString() ?? "")?.Where(x => !string.IsNullOrEmpty(x))?.ToArray() ?? Array.Empty<string>(),
                BString bUrlString when !string.IsNullOrEmpty(bUrlString?.ToString()) => [bUrlString.ToString()],
                _ => Array.Empty<string>()
            };
        }


        return new TorrentMetadata
        {
            Name = torrent.DisplayName,
            AnnounceList = torrent.Trackers.SelectMany(x => x).ToArray(),
            Files = files,
            PieceSize = torrent.PieceSize,
            InfoHash = InfoHash.FromSpan(torrent.OriginalInfoHashBytes),
            UrlList = urlList,
            PieceHashesConcatenated = torrent.Pieces,
            TotalSize = torrent.TotalSize,
            InfoDictionary = infoDictionary
        };
    }
}
