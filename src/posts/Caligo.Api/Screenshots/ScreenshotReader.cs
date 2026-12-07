using Caligo.Catalog.Infrastructure.Screenshots;

namespace Caligo.Api.Screenshots;

public sealed record ReadOutcome(ScreenshotReadRow? Read, string? Error, bool Counts);

public sealed class ScreenshotReader(IScreenOcr ocr, ScreenshotAi ai, IMusicLinks links, TimeProvider time)
{
    public const int MaxPictures = 6;
    private const int MaxLookups = 60;
    private const int MaxAlbumLookups = 25;
    private const int MaxScreenText = 12_000;

    public async Task<ReadOutcome> ReadAsync(IReadOnlyList<byte[]> pictures, CancellationToken cancellationToken)
    {
        var rows = new List<string>();

        for (var i = 0; i < pictures.Count; i++)
        {
            if (pictures.Count > 1)
            {
                rows.Add($"[picture {i + 1}]");
            }

            rows.AddRange(ocr.Read(pictures[i], cancellationToken));
        }

        if (rows.All(row => row.StartsWith("[picture ", StringComparison.Ordinal)))
        {
            return new ReadOutcome(null, "No text was found in these pictures.", false);
        }

        var text = Clip(string.Join('\n', rows), MaxScreenText)!;
        var grounding = new Grounding(rows);
        var kind = await ai.KindAsync(text, cancellationToken);

        if (kind is null)
        {
            return new ReadOutcome(null, "These don't look like a Wrapped or a playlist.", true);
        }

        var read = kind == ScreenshotKind.Wrapped
            ? Wrapped(await ai.WrappedAsync(text, cancellationToken), grounding)
            : Playlist(await ai.PlaylistAsync(text, cancellationToken), grounding);

        if (read.Items.Count == 0)
        {
            return new ReadOutcome(null, "No artists or songs could be read from these pictures.", true);
        }

        read.ScreenText = text;
        read.Pictures = pictures.Count;
        read.CreatedAt = DateTime.SpecifyKind(time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
        read.Summary = Clip(await ai.SummaryAsync(read, cancellationToken), 2000) ?? "";

        await LinkAsync(read, cancellationToken);

        return new ReadOutcome(read, null, true);
    }

    public static ScreenshotReadRow Wrapped(WrappedAnswer answer, Grounding grounding)
    {
        var read = new ScreenshotReadRow
        {
            Kind = ScreenshotKind.Wrapped,
            Service = Clip(answer.Service, 60),
            Year = answer.Year is >= 2000 and <= 2100 ? answer.Year : null,
            MinutesListened = answer.MinutesListened is > 0 and < 600_000 && grounding.ContainsNumber(answer.MinutesListened.Value)
                ? answer.MinutesListened
                : null
        };

        read.Title = Clip(string.Join(' ', new[] { read.Service ?? "Wrapped", read.Year?.ToString() }.Where(part => part is not null)), 200)!;

        foreach (var artist in (answer.TopArtists ?? []).OrderBy(a => a.Rank).Take(10))
        {
            Keep(read, grounding, ScreenshotItemKind.Artist, artist.Rank, artist.Name, null, null);
        }

        foreach (var song in (answer.TopSongs ?? []).OrderBy(s => s.Rank).Take(10))
        {
            Keep(read, grounding, ScreenshotItemKind.Song, song.Rank, song.Title, song.Artist, null);
        }

        var position = 1;

        foreach (var genre in (answer.TopGenres ?? []).Take(5))
        {
            if (Keep(read, grounding, ScreenshotItemKind.Genre, position, genre, null, null))
            {
                position++;
            }
        }

        return read;
    }

    public static ScreenshotReadRow Playlist(PlaylistAnswer answer, Grounding grounding)
    {
        var read = new ScreenshotReadRow
        {
            Kind = ScreenshotKind.Playlist,
            Service = Clip(answer.Service, 60),
            Title = Clip(grounding.Contains(answer.Name) ? answer.Name : null, 200) ?? "Playlist"
        };

        var position = 1;

        foreach (var song in (answer.Songs ?? []).OrderBy(s => s.Position).Take(100))
        {
            if (Keep(read, grounding, ScreenshotItemKind.Song, position, song.Title, song.Artist, song.Album))
            {
                position++;
            }
        }

        return read;
    }

    private static bool Keep(
        ScreenshotReadRow read, Grounding grounding, ScreenshotItemKind kind, int position, string? name, string? artist, string? album)
    {
        if (!grounding.Contains(name))
        {
            read.Dropped++;
            return false;
        }

        if (read.Items.Any(item => item.Kind == kind
                && Grounding.Key(item.Name) == Grounding.Key(name)
                && Grounding.Key(item.Artist) == Grounding.Key(artist)))
        {
            return false;
        }

        read.Items.Add(new ScreenshotItemRow
        {
            Kind = kind,
            Position = position,
            Name = Clip(name, 300)!,
            Artist = grounding.Contains(artist) ? Clip(artist, 300) : null,
            Album = grounding.Contains(album) ? Clip(album, 300) : null
        });

        return true;
    }

    private async Task LinkAsync(ScreenshotReadRow read, CancellationToken cancellationToken)
    {
        var albumLookups = 0;

        foreach (var item in read.Items.Where(item => item.Kind != ScreenshotItemKind.Genre).Take(MaxLookups))
        {
            if (item.Kind == ScreenshotItemKind.Artist)
            {
                item.ArtistId = await links.ArtistIdAsync(item.Name, cancellationToken);

                if (item.ArtistId is null && albumLookups++ < MaxAlbumLookups)
                {
                    item.CurationLine = Clip(await links.ArtistAlbumLineAsync(item.Name, cancellationToken), 700);
                }

                continue;
            }

            if (item.Artist is null)
            {
                continue;
            }

            var first = FirstArtist(item.Artist);
            item.ContentId = await links.ContentIdAsync(item.Artist, item.Name, cancellationToken)
                ?? (first == item.Artist ? null : await links.ContentIdAsync(first, item.Name, cancellationToken));

            if (item.ContentId is null && albumLookups++ < MaxAlbumLookups)
            {
                item.CurationLine = Clip(
                    await links.SongAlbumLineAsync(first, item.Name, cancellationToken)
                    ?? (item.Album is null ? null : $"{first} - {item.Album}"),
                    700);
            }
        }
    }

    public static string FirstArtist(string artists)
    {
        foreach (var separator in new[] { ", ", " feat. ", " ft. ", " featuring " })
        {
            var at = artists.IndexOf(separator, StringComparison.OrdinalIgnoreCase);

            if (at > 0)
            {
                artists = artists[..at];
            }
        }

        return artists.Trim();
    }

    private static string? Clip(string? text, int length)
    {
        var trimmed = text?.Trim();

        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length <= length ? trimmed : trimmed[..length];
    }
}
