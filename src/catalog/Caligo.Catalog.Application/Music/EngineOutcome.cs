using System.Globalization;
using System.Text.RegularExpressions;

namespace Caligo.Catalog.Application.Music;

public enum FetchResult
{
    Fetched,
    Duplicate,
    Failed
}

public sealed record FetchProgress(int? Expected, int? Done, string? Text);

public sealed record FetchOutcome(FetchResult Result, string? Folder, string Message, int? Expected, int Fetched);

public static partial class EngineOutcome
{
    private const string Ready = "SUCCESS. Album ready at: ";
    private const string Found = ">> Album found at ";
    private const string Public = "Album is public";

    public static FetchProgress Progress(string line)
    {
        var queued = Queueing().Match(line);

        if (queued.Success)
        {
            return new FetchProgress(Number(queued.Groups[1].Value), 0, "Waiting to download");
        }

        var step = Downloading().Match(line);

        return step.Success
            ? new FetchProgress(
                Number(step.Groups[2].Value),
                Number(step.Groups[1].Value) - 1,
                $"Downloading {step.Groups[1].Value} of {step.Groups[2].Value}")
            : new FetchProgress(null, null, null);
    }

    public static FetchOutcome Read(IReadOnlyList<string> lines)
    {
        int? expected = null;

        foreach (var line in lines)
        {
            if (Progress(line).Expected is { } count)
            {
                expected = count;
            }
        }

        var trackFailures = lines.Count(line => line.TrimStart().StartsWith("Failed:", StringComparison.Ordinal));

        foreach (var line in lines.Reverse())
        {
            var text = line.Trim();

            if (text.StartsWith(Ready, StringComparison.Ordinal))
            {
                var fetched = expected is { } total ? Math.Max(total - trackFailures, 0) : 0;

                return new FetchOutcome(FetchResult.Fetched, text[Ready.Length..].Trim(), "Added.", expected, fetched);
            }
        }

        var found = lines.Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith(Found, StringComparison.Ordinal));

        if (found is not null)
        {
            var folder = found[Found.Length..];
            var end = folder.IndexOf(". Updating permissions", StringComparison.Ordinal);
            folder = end >= 0 ? folder[..end] : folder.TrimEnd('.');

            return lines.Any(line => line.Contains(Public, StringComparison.Ordinal))
                ? new FetchOutcome(FetchResult.Duplicate, folder, "It's already in the Thesaurarium.", expected, 0)
                : new FetchOutcome(FetchResult.Fetched, folder, "It was already downloaded and is waiting to be published.", expected, 0);
        }

        var failure = lines.Select(line => line.Trim()).LastOrDefault(line =>
            line.StartsWith("Metadata Fetch Failed", StringComparison.Ordinal) ||
            line.StartsWith("FAILURE:", StringComparison.Ordinal) ||
            line.StartsWith("ERROR:", StringComparison.Ordinal));

        return new FetchOutcome(
            FetchResult.Failed,
            null,
            failure is null ? "The download stopped before it finished." : Plain(failure),
            expected,
            0);
    }

    private static string Plain(string failure) =>
        failure.StartsWith("Metadata Fetch Failed", StringComparison.Ordinal) ? "The album's details couldn't be read."
        : failure.Contains("No tracks downloaded", StringComparison.Ordinal) ? "No songs could be downloaded."
        : "The download couldn't start.";

    private static int Number(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^>> Queueing (\d+) tracks")]
    private static partial Regex Queueing();

    [GeneratedRegex(@"^\[(\d+)/(\d+)\] Downloading:")]
    private static partial Regex Downloading();
}
