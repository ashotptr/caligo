using Caligo.Catalog.Infrastructure.Music;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Caligo.Api.Tests;

public sealed class MixtapeFoldersTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mixtape").FullName;
    private readonly FakeTimeProvider _time = new();
    private DateTime _stamp = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() => Directory.Delete(_root, true);

    private void Album(string folder, params string[] owners)
    {
        Directory.CreateDirectory(Path.Combine(_root, folder));

        var metadata = Path.Combine(_root, folder, "metadata.json");
        var listed = string.Join(",", owners.Select(owner => $"\"{owner}\""));

        File.WriteAllText(metadata,
            $$"""{"albumTitle":"{{folder}} title","albumArtist":"Band","coverFile":"a.png","tracks":[{"file":"one.mp3"},{"file":"two.mp3"}],"owners":[{{listed}}]}""");
        _stamp = _stamp.AddMinutes(1);
        File.SetLastWriteTimeUtc(metadata, _stamp);
    }

    private static string[] Names(IEnumerable<WaitingAlbum> albums) => albums.Select(album => album.Folder).ToArray();

    [Fact]
    public void OnlyAlbumsThatSomebodyAskedFor_AreWaiting()
    {
        Album("asked", "ann");
        Album("public");
        Directory.CreateDirectory(Path.Combine(_root, "unfinished"));
        var folders = new MixtapeFolders(_time);

        var waiting = folders.Waiting(_root).Single();

        Assert.Equal(("asked", "asked title", "Band", 2, "a.png"),
            (waiting.Folder, waiting.Title, waiting.Artist, waiting.Tracks, waiting.Cover));
        Assert.Equal(new[] { "ann" }, waiting.Owners);
    }

    [Fact]
    public void AnApprovedOrRemovedAlbum_LeavesTheListAtOnce()
    {
        Album("approved", "ann");
        Album("removed", "bob");
        Album("still", "cat");
        var folders = new MixtapeFolders(_time);
        folders.Scan(_root);

        Album("approved");
        Directory.Delete(Path.Combine(_root, "removed"), true);

        Assert.Equal(new[] { "still" }, Names(folders.Waiting(_root)));
    }

    [Fact]
    public void ANewAlbum_IsSeenAtTheNextLook()
    {
        Album("first", "ann");
        var folders = new MixtapeFolders(_time);
        folders.Scan(_root);

        Album("second", "bob");

        Assert.Equal(new[] { "first" }, Names(folders.Waiting(_root)));

        folders.Scan(_root);

        Assert.Equal(new[] { "first", "second" }, Names(folders.Waiting(_root)));

        Album("third", "cat");
        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(new[] { "first", "second", "third" }, Names(folders.Waiting(_root)));
    }

    [Fact]
    public void TheScan_DescribesEveryFolderByItsMetadata()
    {
        Album("b", "ann");
        Album("a");
        Directory.CreateDirectory(Path.Combine(_root, "c"));
        var a = new FileInfo(Path.Combine(_root, "a", "metadata.json"));
        var b = new FileInfo(Path.Combine(_root, "b", "metadata.json"));

        var print = new MixtapeFolders(_time).Scan(_root);

        Assert.Equal(
            $"a:{a.LastWriteTimeUtc.Ticks}/{a.Length};b:{b.LastWriteTimeUtc.Ticks}/{b.Length};c:;",
            print);
    }

    [Fact]
    public void AMissingLibrary_HasNothingWaiting()
    {
        var folders = new MixtapeFolders(_time);

        Assert.Empty(folders.Waiting(Path.Combine(_root, "nowhere")));
        Assert.Equal(string.Empty, folders.Scan(Path.Combine(_root, "nowhere")));
    }
}
