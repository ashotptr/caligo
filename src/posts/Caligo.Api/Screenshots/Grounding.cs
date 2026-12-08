using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Caligo.Api.Screenshots;

public sealed partial class Grounding
{
    private readonly List<string[]> _rows;
    private readonly string _all;
    private readonly HashSet<string> _numbers;

    public Grounding(IEnumerable<string> rows)
    {
        var lines = rows.ToList();
        _rows = lines.Select(Words).Where(words => words.Length > 0).ToList();
        _all = " " + string.Join(' ', _rows.Select(words => string.Join(' ', words))) + " ";
        _numbers = lines
            .SelectMany(line => NumberPattern().Matches(line))
            .Select(match => new string(match.Value.Where(char.IsAsciiDigit).ToArray()))
            .ToHashSet();
    }

    public bool Contains(string? text)
    {
        var words = Words(text);

        if (words.Length == 0)
        {
            return false;
        }

        var phrase = string.Join(' ', words);

        if (_all.Contains(" " + phrase + " ", StringComparison.Ordinal))
        {
            return true;
        }

        if (phrase.Length < 4)
        {
            return false;
        }

        var allowed = Math.Max(1, phrase.Length / 5);

        foreach (var row in _rows)
        {
            for (var size = Math.Max(1, words.Length - 1); size <= words.Length + 1; size++)
            {
                for (var start = 0; start + size <= row.Length; start++)
                {
                    var window = string.Join(' ', row, start, size);

                    if (Math.Abs(window.Length - phrase.Length) <= allowed && Distance(window, phrase) <= allowed)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public bool ContainsNumber(long number) => _numbers.Contains(number.ToString(CultureInfo.InvariantCulture));

    public static string Key(string? text) => string.Join(' ', Words(text));

    internal static string[] Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var plain = new StringBuilder(text.Length);

        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }

        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    internal static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];

        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;

            for (var j = 1; j <= b.Length; j++)
            {
                var swap = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + swap);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    [GeneratedRegex(@"\d{1,3}(?:[,. ]\d{3})+|\d+")]
    internal static partial Regex NumberPattern();
}
