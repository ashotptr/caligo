namespace Caligo.Catalog.Domain.Music;

public class MusicLicence
{
    public const int MaxNameLength = 120;
    public const int MaxTextLength = 500;

    public int ContentId { get; set; }

    public string LicenceName { get; set; } = string.Empty;

    public string? LicenceUrl { get; set; }

    public string? Attribution { get; set; }

    public string? SourceName { get; set; }

    public string? SourceUrl { get; set; }

    public DateTime UpdatedAt { get; set; }

    public static string? Link(string? url) =>
        url is { Length: > 0 and <= MaxTextLength } &&
        Uri.TryCreate(url, UriKind.Absolute, out var parsed) &&
        (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp)
            ? url
            : null;

    public static string? Fit(string? text, int length) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim().Length <= length ? text.Trim() : text.Trim()[..length];
}
