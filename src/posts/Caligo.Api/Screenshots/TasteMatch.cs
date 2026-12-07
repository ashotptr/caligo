using Caligo.Catalog.Infrastructure.Screenshots;

namespace Caligo.Api.Screenshots;

public sealed record TasteMatch(
    int Score,
    IReadOnlyList<string> SharedArtists,
    IReadOnlyList<string> SharedSongs,
    IReadOnlyList<string> SharedGenres)
{
    public static TasteMatch Of(ScreenshotReadRow a, ScreenshotReadRow b)
    {
        var artists = Shared(Artists(a), Artists(b));
        var songs = Shared(Songs(a), Songs(b));
        var genres = Shared(Named(a, ScreenshotItemKind.Genre), Named(b, ScreenshotItemKind.Genre));

        var score = 0.5 * artists.Overlap + 0.2 * songs.Overlap + 0.3 * genres.Overlap;

        return new TasteMatch((int)Math.Round(100 * score), artists.Names, songs.Names, genres.Names);
    }

    private static Dictionary<string, string> Artists(ScreenshotReadRow read)
    {
        var names = Named(read, ScreenshotItemKind.Artist);

        foreach (var song in read.Items.Where(i => i.Kind == ScreenshotItemKind.Song && i.Artist is not null))
        {
            names.TryAdd(Grounding.Key(song.Artist), song.Artist!);
        }

        return names;
    }

    private static Dictionary<string, string> Songs(ScreenshotReadRow read) =>
        read.Items
            .Where(i => i.Kind == ScreenshotItemKind.Song)
            .GroupBy(i => Grounding.Key(i.Name) + "|" + Grounding.Key(i.Artist))
            .ToDictionary(g => g.Key, g => g.First().Artist is { } artist ? $"{g.First().Name} by {artist}" : g.First().Name);

    private static Dictionary<string, string> Named(ScreenshotReadRow read, ScreenshotItemKind kind) =>
        read.Items
            .Where(i => i.Kind == kind)
            .GroupBy(i => Grounding.Key(i.Name))
            .Where(g => g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.First().Name);

    private static (double Overlap, List<string> Names) Shared(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        var names = a.Where(pair => b.ContainsKey(pair.Key)).Select(pair => pair.Value).ToList();
        var smaller = Math.Min(a.Count, b.Count);

        return (smaller == 0 ? 0 : (double)names.Count / smaller, names);
    }
}
