using System.Text.RegularExpressions;

namespace Caligo.Catalog.Application.Music;

public static class MusicArtists
{
    public const string Separator = ",\u00A0";

    private static readonly HashSet<string> GenericNames = new(StringComparer.Ordinal)
    {
        "cast", "the cast", "original cast", "various", "various artists", "va", "v.a.", "unknown", "unknown artist",
        "soundtrack", "original soundtrack", "ost", "artist", "artists"
    };

    private static readonly Regex FeaturedPart = new(
        @"[\(\[]\s*(?:feat\.?|ft\.?|featuring)\s+([^\)\]]+)[\)\]]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NameBreak = new(
        @"\s*,\s*|\s+&\s+|\s+and\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> Split(string name)
    {
        var parts = name.Split(Separator)
            .Select(Clean)
            .Where(part => part.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return parts.Count > 0 ? parts : new[] { Clean(name) };
    }

    public static bool IsGeneric(string name)
    {
        var words = Regex.Replace(Clean(name).ToLowerInvariant(), @"\s+", " ");

        return GenericNames.Contains(words)
            || words.StartsWith("cast of ", StringComparison.Ordinal)
            || words.StartsWith("the cast of ", StringComparison.Ordinal)
            || (words.StartsWith("original ", StringComparison.Ordinal)
                && (words.EndsWith(" cast", StringComparison.Ordinal)
                    || words.EndsWith(" cast recording", StringComparison.Ordinal)
                    || words.Contains(" cast of ", StringComparison.Ordinal)));
    }

    public static IReadOnlyList<string> Featured(string title)
    {
        var names = new List<string>();

        foreach (Match match in FeaturedPart.Matches(title))
        {
            var whole = Clean(match.Groups[1].Value);

            names.Add(whole);
            names.AddRange(NameBreak.Split(whole).Select(Clean));
        }

        return names.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Clean(string name) => name.Trim();
}
