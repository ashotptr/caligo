namespace Caligo.Catalog.Application.Contents;

public static class ReleaseAdded
{
    public const string Mine = "mine";
    public const string Others = "others";
    public const string NewReleases = "new";
    public const string CurationName = "New releases";

    public static string? Parse(string? value)
    {
        var added = value?.Trim().ToLowerInvariant();

        return added is Mine or Others or NewReleases ? added : null;
    }
}
