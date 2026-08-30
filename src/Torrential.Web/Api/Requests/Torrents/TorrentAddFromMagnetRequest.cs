namespace Torrential.Web.Api.Requests.Torrents
{
    public class TorrentAddFromMagnetRequest
    {
        public required string MagnetUri { get; init; }
        public string? CompletedPath { get; init; }
        public int? DesiredSeedTimeDays { get; init; }
    }
}
