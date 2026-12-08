using System.Text;
using System.Text.RegularExpressions;
using Caligo.Api.Screenshots;

namespace Caligo.Api.PdfImport;

public sealed record DraftPost(string Title, string Content, IReadOnlyList<string> Tags, int Dropped);

public static partial class PdfDraft
{
    private const int MaxTitle = 200;
    private const int MaxTags = 5;

    public static DraftPost Build(string fileName, IReadOnlyList<PdfPage> pages, OutlineAnswer answer)
    {
        var lines = pages.SelectMany(page => page.Lines).ToList();
        var text = new Grounding(lines);
        var dropped = 0;

        var title = Clean(answer.Title);

        if (title is not null && !text.Contains(title))
        {
            dropped++;
            title = null;
        }

        var headings = new List<string>();

        foreach (var heading in (answer.Headings ?? []).Select(Clean).OfType<string>())
        {
            if (lines.Any(line => SameLine(line, heading)))
            {
                headings.Add(heading);
            }
            else
            {
                dropped++;
            }
        }

        var points = new List<string>();

        foreach (var point in answer.KeyPoints ?? [])
        {
            var page = pages.FirstOrDefault(p => p.Number == point.Page);
            var said = Clean(point.Point);

            if (page is null || said is null || !new Grounding(page.Lines).Contains(point.Quote))
            {
                dropped++;
                continue;
            }

            points.Add($"- {said} (page {page.Number})");
        }

        var summary = new List<string>();

        foreach (var sentence in Sentences(answer.Summary))
        {
            if (Numbers(sentence).All(text.ContainsNumber))
            {
                summary.Add(sentence);
            }
            else
            {
                dropped++;
            }
        }

        var content = new StringBuilder();

        if (summary.Count > 0)
        {
            content.Append(string.Join(' ', summary)).Append("\n\n");
        }

        if (points.Count > 0)
        {
            content.Append("**Key points**\n\n").Append(string.Join('\n', points)).Append("\n\n");
        }

        Body(content, lines, title, headings);

        var tags = (answer.Tags ?? []).Select(Tag).OfType<string>().Distinct().Take(MaxTags).ToList();

        return new DraftPost(Clip(title ?? TitleFrom(fileName), MaxTitle), content.ToString().TrimEnd() + "\n", tags, dropped);
    }

    public static string TitleFrom(string fileName)
    {
        var name = Spaces().Replace(Path.GetFileNameWithoutExtension(fileName).Replace('_', ' ').Replace('-', ' '), " ").Trim();

        return name.Length == 0 ? "Imported PDF" : name;
    }

    private static void Body(StringBuilder content, IReadOnlyList<string> lines, string? title, IReadOnlyList<string> headings)
    {
        var next = 0;
        var titleSeen = title is null;
        var paragraph = new StringBuilder();

        void Flush()
        {
            if (paragraph.Length > 0)
            {
                content.Append(paragraph).Append("\n\n");
                paragraph.Clear();
            }
        }

        foreach (var raw in lines)
        {
            var line = Spaces().Replace(raw, " ").Trim();

            if (line.Length == 0)
            {
                Flush();
                continue;
            }

            if (!titleSeen && SameLine(line, title!))
            {
                titleSeen = true;
                Flush();
                continue;
            }

            if (next < headings.Count && SameLine(line, headings[next]))
            {
                Flush();
                content.Append("## ").Append(headings[next]).Append("\n\n");
                next++;
                continue;
            }

            if (paragraph.Length == 0)
            {
                paragraph.Append(line);
            }
            else if (paragraph[^1] == '-' && char.IsLower(line[0]))
            {
                paragraph.Length--;
                paragraph.Append(line);
            }
            else
            {
                paragraph.Append(' ').Append(line);
            }
        }

        Flush();
    }

    private static bool SameLine(string line, string target)
    {
        var a = Grounding.Key(line);
        var b = Grounding.Key(target);

        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        return a == b || (Math.Abs(a.Length - b.Length) <= Math.Max(1, b.Length / 10) && new Grounding([line]).Contains(target));
    }

    private static IEnumerable<string> Sentences(string? text) =>
        SentenceEnd().Split(text ?? "").Select(Clean).OfType<string>();

    private static IEnumerable<long> Numbers(string sentence) =>
        Grounding.NumberPattern().Matches(sentence)
            .Select(match => long.TryParse(new string(match.Value.Where(char.IsAsciiDigit).ToArray()), out var number) ? number : -1)
            .Where(number => number >= 0);

    private static string? Tag(string? tag)
    {
        var plain = Clean(tag)?.ToLowerInvariant();

        return plain is { Length: >= 2 and <= 30 } && plain.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-') ? plain : null;
    }

    private static string? Clean(string? text)
    {
        var plain = text is null ? "" : Spaces().Replace(text, " ").Trim();

        return plain.Length == 0 ? null : plain;
    }

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..length].TrimEnd();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceEnd();
}
