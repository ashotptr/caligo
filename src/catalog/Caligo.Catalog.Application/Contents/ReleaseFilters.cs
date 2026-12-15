namespace Caligo.Catalog.Application.Contents;

public sealed record ReleaseFilters(string? Kind = null, int? Decade = null, string? Sort = null)
{
    public const int FirstDecade = 1900;
    public const int LastDecade = 2090;

    public static ReleaseFilters Parse(string? kind, int? decade, string? sort)
    {
        var shape = kind?.Trim().ToLowerInvariant();
        var order = sort?.Trim().ToLowerInvariant();

        return new ReleaseFilters(
            shape is ReleaseKinds.Album or ReleaseKinds.Single ? shape : null,
            decade is >= FirstDecade and <= LastDecade && decade % 10 == 0 ? decade : null,
            order is ReleaseSorts.Added or ReleaseSorts.Newest or ReleaseSorts.Oldest or ReleaseSorts.Plays ? order : null);
    }
}

public static class ReleaseSorts
{
    public const string Title = "title";
    public const string Added = "added";
    public const string Newest = "newest";
    public const string Oldest = "oldest";
    public const string Plays = "plays";
}

public static class ArtistSorts
{
    public const string Name = "name";
    public const string Songs = "songs";
    public const string Plays = "plays";

    public static string? Parse(string? sort)
    {
        var order = sort?.Trim().ToLowerInvariant();

        return order is Songs or Plays ? order : null;
    }
}
