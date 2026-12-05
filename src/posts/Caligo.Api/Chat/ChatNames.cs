using System.Text;

namespace Caligo.Api.Chat;

public static class ChatNames
{
    public const int MaxBytes = 24;

    public static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var builder = new StringBuilder();
        var bytes = 0;
        var space = false;

        foreach (var rune in name.Trim().EnumerateRunes())
        {
            var keep = Rune.IsLetterOrDigit(rune) || rune.Value is '-' or '_' or '.';

            if (!keep)
            {
                if (Rune.IsWhiteSpace(rune) && builder.Length > 0)
                {
                    space = true;
                }

                continue;
            }

            var needed = rune.Utf8SequenceLength + (space ? 1 : 0);

            if (bytes + needed > MaxBytes)
            {
                break;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(rune.ToString());
            bytes += needed;
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    public static string Unique(string name, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);

        if (!used.Contains(name))
        {
            return name;
        }

        for (var number = 2; ; number++)
        {
            var suffix = " " + number;
            var candidate = Cut(name, MaxBytes - Encoding.UTF8.GetByteCount(suffix)).TrimEnd() + suffix;

            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    public static string Guest(IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);

        for (var number = 1; ; number++)
        {
            var candidate = "Guest-" + number;

            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static string Cut(string value, int maxBytes)
    {
        var builder = new StringBuilder();
        var bytes = 0;

        foreach (var rune in value.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > maxBytes)
            {
                break;
            }

            builder.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }

        return builder.ToString();
    }
}
