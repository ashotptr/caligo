using System.Text;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Music;
using Microsoft.Extensions.Options;
using Xunit;

namespace Caligo.Api.Tests;

public sealed class CaligoMusicLibraryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("library").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private string Folder(string album) => Path.Combine(_root, "mixtape", album);

    private CaligoMusicLibrary Library() => new(Options.Create(new CatalogOptions { CaligoPublicRoot = _root }));

    private void Metadata(string album, string owner = "ann") =>
        File.WriteAllText(Path.Combine(Folder(album), "metadata.json"),
            $$"""{"albumTitle":"{{album}}","albumArtist":"Band","tracks":[{"file":"one.mp3","title":"One"}],"owners":["{{owner}}"]}""");

    private void Song(string album, int number)
    {
        var text = Encoding.ASCII.GetBytes($"\0{number}");
        var frame = Encoding.ASCII.GetBytes("TRCK").Concat(new byte[] { 0, 0, 0, (byte)text.Length, 0, 0 }).Concat(text).ToArray();
        var tag = new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, (byte)frame.Length }.Concat(frame).ToArray();

        using var file = new FileStream(Path.Combine(Folder(album), "one.mp3"), FileMode.OpenOrCreate);

        file.Write(tag);
        file.SetLength(tag.Length);
    }

    private void Album(string album)
    {
        Directory.CreateDirectory(Folder(album));
        Song(album, 1);
        Metadata(album);
    }

    private static async Task<Dictionary<string, int?>> NumbersAsync(CaligoMusicLibrary library) =>
        (await library.ReadAsync()).Releases.ToDictionary(release => release.Title, release => release.Tracks.Single().TrackNumber);

    [Fact]
    public async Task OnlyAnAlbumThatChanged_HasItsSongsOpenedAgain()
    {
        Album("same");
        Album("changed");
        var library = Library();

        Assert.Equal(new Dictionary<string, int?> { ["changed"] = 1, ["same"] = 1 }, await NumbersAsync(library));

        Song("same", 2);
        Song("changed", 2);
        Metadata("changed", "everyone");
        Album("new");

        Assert.Equal(new Dictionary<string, int?> { ["changed"] = 2, ["new"] = 1, ["same"] = 1 }, await NumbersAsync(library));
    }

    [Fact]
    public async Task AnAlbumWithAMissingSong_IsLookedAtAgainEveryTime()
    {
        Directory.CreateDirectory(Folder("broken"));
        Metadata("broken");
        var library = Library();

        var first = await library.ReadAsync();
        var second = await library.ReadAsync();

        Assert.Equal(new[] { "mixtape/broken/one.mp3: the file is missing." }, first.Problems);
        Assert.Equal(first.Problems, second.Problems);

        Song("broken", 3);

        Assert.Equal(3, (await NumbersAsync(library))["broken"]);
    }
}
