using System.Text.RegularExpressions;

namespace Caligo.Catalog.Application.Music;

public enum LineKind
{
    SpotifyLink,
    ArtistAndAlbum,
    Invalid
}

public sealed record MusicLine(int Number, string Text, LineKind Kind, string? Url, string? SpotifyAlbumId, string? Artist, string? Album);

public static partial class MusicLines
{
    public const string Help = "Use a Spotify link, or write it as \"Artist - Album\".";

    public static IReadOnlyList<MusicLine> Read(string? text)
    {
        var lines = new List<MusicLine>();
        var number = 0;

        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            number++;

            var line = raw.Trim().TrimStart('﻿');

            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            lines.Add(Classify(number, line));
        }

        return lines;
    }

    public static string? ReleaseLink(string? text)
    {
        var line = text?.Trim() ?? string.Empty;
        var spotify = SpotifyLink().Match(line);

        if (spotify.Success)
        {
            return $"https://open.spotify.com/{spotify.Groups["kind"].Value.ToLowerInvariant()}/{spotify.Groups["id"].Value}";
        }

        var deezer = DeezerLink().Match(line);

        return deezer.Success
            ? $"https://www.deezer.com/{deezer.Groups["kind"].Value.ToLowerInvariant()}/{deezer.Groups["id"].Value}"
            : null;
    }

    public static MusicLine Classify(int number, string line)
    {
        var link = SpotifyLink().Match(line);

        if (link.Success)
        {
            var kind = link.Groups["kind"].Value.ToLowerInvariant();
            var id = link.Groups["id"].Value;
            var url = $"https://open.spotify.com/{kind}/{id}";

            return new MusicLine(number, line, LineKind.SpotifyLink, url, kind == "album" ? id : null, null, null);
        }

        var parts = ArtistDashAlbum().Match(line);

        if (parts.Success && line.Length <= 300)
        {
            var artist = parts.Groups["artist"].Value.Trim();
            var album = parts.Groups["album"].Value.Trim();

            if (artist.Length > 0 && album.Length > 0)
            {
                return new MusicLine(number, line, LineKind.ArtistAndAlbum, null, null, artist, album);
            }
        }

        return new MusicLine(number, line, LineKind.Invalid, null, null, null, null);
    }

    [GeneratedRegex(@"^(?:https?://open\.spotify\.com/(?:intl-[a-z]{2}(?:-[a-z]{2})?/)?|spotify:)(?<kind>album|track|playlist)[/:](?<id>[A-Za-z0-9]{10,40})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SpotifyLink();

    [GeneratedRegex(@"^https?://(?:www\.)?deezer\.com/(?:[a-z]{2}/)?(?<kind>album|track|playlist)/(?<id>[0-9]{1,20})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DeezerLink();

    [GeneratedRegex(@"^(?<artist>.+?)\s+[-–—]\s+(?<album>.+)$")]
    private static partial Regex ArtistDashAlbum();
}
