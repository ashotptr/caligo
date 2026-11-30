using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public record JamendoAlbumDto(
    string Id, string Name, string Artist, string? Image, string? ReleaseDate, string Url, int Tracks, IReadOnlyList<string> Licences);

public record LicensedLinksCommand(
    string? Title,
    string? Artist,
    string? SourceName,
    string? SourceUrl,
    string? LicenceName,
    string? LicenceUrl,
    string? Attribution,
    string? CoverUrl,
    string? Tracks);

public static partial class Licences
{
    public static string NameOf(string? url)
    {
        var match = url is null ? Match.Empty : CreativeCommons().Match(url);

        if (!match.Success)
        {
            return "Creative Commons";
        }

        return match.Groups["kind"].Value.Equals("publicdomain", StringComparison.OrdinalIgnoreCase)
            ? match.Groups["code"].Value.Equals("zero", StringComparison.OrdinalIgnoreCase) ? $"CC0 {match.Groups["version"].Value}" : "Public domain"
            : $"CC {match.Groups["code"].Value.ToUpperInvariant()} {match.Groups["version"].Value}";
    }

    [GeneratedRegex(@"creativecommons\.org/(?<kind>licenses|publicdomain)/(?<code>[a-z-]+)/(?<version>[0-9.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CreativeCommons();
}

public class LicensedMusicService
{
    public const int MaxTracks = 60;

    private readonly IJamendoCatalog _jamendo;
    private readonly MusicRequestService _requests;
    private readonly ICatalogViewer _viewer;

    public LicensedMusicService(IJamendoCatalog jamendo, MusicRequestService requests, ICatalogViewer viewer)
    {
        _jamendo = jamendo;
        _requests = requests;
        _viewer = viewer;
    }

    public async Task<Result<IReadOnlyList<JamendoAlbumDto>>> SearchJamendoAsync(
        string? query, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<IReadOnlyList<JamendoAlbumDto>>.Forbidden();
        }

        if (!_jamendo.IsConfigured)
        {
            return Result<IReadOnlyList<JamendoAlbumDto>>.Unavailable("Jamendo isn't set up yet. An admin adds its key first.");
        }

        var text = query?.Trim();

        if (string.IsNullOrEmpty(text) || text.Length > 100)
        {
            return Result<IReadOnlyList<JamendoAlbumDto>>.Invalid("Search with up to 100 characters.");
        }

        var albums = await _jamendo.SearchAsync(text, cancellationToken);

        return Result<IReadOnlyList<JamendoAlbumDto>>.Ok(albums
            .Select(album => new JamendoAlbumDto(
                album.Id,
                album.Name,
                album.Artist,
                album.Image,
                album.ReleaseDate,
                album.PageUrl,
                album.Tracks.Count,
                album.Tracks.Select(track => Licences.NameOf(track.LicenceUrl)).Distinct().ToList()))
            .ToList());
    }

    public async Task<Result<MusicRequestDto>> AddJamendoAsync(string? albumId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<MusicRequestDto>.Forbidden("ACCESS DENIED: CURATORS ONLY");
        }

        if (!_jamendo.IsConfigured)
        {
            return Result<MusicRequestDto>.Unavailable("Jamendo isn't set up yet. An admin adds its key first.");
        }

        if (string.IsNullOrWhiteSpace(albumId) || albumId.Length > 20 || !albumId.All(char.IsAsciiDigit))
        {
            return Result<MusicRequestDto>.Invalid("Choose a Jamendo album.");
        }

        var album = await _jamendo.AlbumAsync(albumId, cancellationToken);

        if (album is null || album.Tracks.Count == 0)
        {
            return Result<MusicRequestDto>.NotFound("That album has no songs its artist lets people download.");
        }

        var licence = album.Tracks
            .GroupBy(track => track.LicenceUrl ?? string.Empty)
            .OrderByDescending(group => group.Count())
            .First().Key;

        var payload = new JsonObject
        {
            ["title"] = album.Name,
            ["artist"] = album.Artist,
            ["licence"] = new JsonObject { ["name"] = Licences.NameOf(licence), ["url"] = MusicLicence.Link(licence) },
            ["attribution"] = $"Music by {album.Artist}, from Jamendo",
            ["source"] = new JsonObject { ["name"] = "Jamendo", ["url"] = album.PageUrl },
            ["cover"] = album.Image,
            ["tracks"] = new JsonArray(album.Tracks
                .OrderBy(track => track.Position)
                .Take(MaxTracks)
                .Select(track => (JsonNode)new JsonObject
                {
                    ["url"] = track.DownloadUrl,
                    ["title"] = track.Title,
                    ["licence"] = new JsonObject { ["name"] = Licences.NameOf(track.LicenceUrl), ["url"] = MusicLicence.Link(track.LicenceUrl) },
                    ["attribution"] = $"{track.Artist}, on Jamendo",
                    ["source"] = new JsonObject { ["name"] = "Jamendo", ["url"] = track.PageUrl }
                })
                .ToArray())
        };

        return await _requests.QueueAsync(
            new MusicRequest
            {
                Source = MusicRequest.JamendoSource,
                FetchKind = MusicRequest.LicensedFetch,
                Priority = MusicRequest.PriorityNow,
                Query = $"jamendo:{album.Id}",
                JamendoAlbumId = album.Id,
                Title = album.Name,
                Artist = album.Artist,
                Payload = payload.ToJsonString(),
                RequestedBy = caller.UserId!,
                OwnerName = _viewer.UserName ?? caller.UserId!
            },
            checkRemovals: true,
            cancellationToken);
    }

    public async Task<Result<MusicRequestDto>> AddLinksAsync(
        LicensedLinksCommand command, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<MusicRequestDto>.Forbidden("ACCESS DENIED: CURATORS ONLY");
        }

        var title = MusicLicence.Fit(command.Title, 200);
        var artist = MusicLicence.Fit(command.Artist, 200);
        var licenceName = MusicLicence.Fit(command.LicenceName, MusicLicence.MaxNameLength);
        var sourceUrl = MusicLicence.Link(command.SourceUrl?.Trim());

        if (title is null || artist is null || licenceName is null || sourceUrl is null)
        {
            return Result<MusicRequestDto>.Invalid("Fill in the album, the artist, the licence and the page it comes from.");
        }

        var tracks = new JsonArray();
        var number = 0;

        foreach (var raw in (command.Tracks ?? string.Empty).Split('\n'))
        {
            number++;
            var line = raw.Trim();

            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf('|');
            var url = (separator < 0 ? line : line[..separator]).Trim();
            var trackTitle = separator < 0 ? null : MusicLicence.Fit(line[(separator + 1)..], 200);

            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps || url.Length > 1000)
            {
                return Result<MusicRequestDto>.Invalid($"Line {number} needs an https link to the mp3.");
            }

            tracks.Add(new JsonObject { ["url"] = url, ["title"] = trackTitle ?? $"Track {tracks.Count + 1}" });
        }

        if (tracks.Count == 0 || tracks.Count > MaxTracks)
        {
            return Result<MusicRequestDto>.Invalid($"Add between 1 and {MaxTracks} songs.");
        }

        var cover = MusicLicence.Link(command.CoverUrl?.Trim());

        var payload = new JsonObject
        {
            ["title"] = title,
            ["artist"] = artist,
            ["licence"] = new JsonObject { ["name"] = licenceName, ["url"] = MusicLicence.Link(command.LicenceUrl?.Trim()) },
            ["attribution"] = MusicLicence.Fit(command.Attribution, MusicLicence.MaxTextLength),
            ["source"] = new JsonObject
            {
                ["name"] = MusicLicence.Fit(command.SourceName, MusicLicence.MaxNameLength) ?? new Uri(sourceUrl).Host,
                ["url"] = sourceUrl
            },
            ["cover"] = cover is not null && cover.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? cover : null,
            ["tracks"] = tracks
        };

        return await _requests.QueueAsync(
            new MusicRequest
            {
                Source = MusicRequest.LinkSource,
                FetchKind = MusicRequest.LicensedFetch,
                Priority = MusicRequest.PriorityNow,
                Query = sourceUrl,
                Title = title,
                Artist = artist,
                Payload = payload.ToJsonString(),
                RequestedBy = caller.UserId!,
                OwnerName = _viewer.UserName ?? caller.UserId!
            },
            checkRemovals: true,
            cancellationToken);
    }
}
