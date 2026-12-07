using Caligo.Api.Screenshots;
using Caligo.Catalog.Infrastructure.Screenshots;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiaSharp;
using Xunit;

namespace Caligo.Api.Tests.Screenshots;

public class ScreenTextTests
{
    private static readonly Grounding Screen = new([
        "Top Artists",
        "1 Phoebe Bridgers",
        "2 Sigur Rós",
        "3 Tay1or Swift",
        "Weird Fishes/ Arpeggi   Radiohead",
        "Minutes Listened 43,210"
    ]);

    [Theory]
    [InlineData("Phoebe Bridgers")]
    [InlineData("phoebe bridgers")]
    [InlineData("Sigur Ros")]
    [InlineData("Weird Fishes/Arpeggi")]
    [InlineData("Taylor Swift")]
    public void FindsNamesThatAreInThePicture(string name) => Assert.True(Screen.Contains(name));

    [Theory]
    [InlineData("Lana Del Rey")]
    [InlineData("Radiohead Remix")]
    [InlineData("")]
    [InlineData(null)]
    public void RejectsNamesThatAreNot(string? name) => Assert.False(Screen.Contains(name));

    [Fact]
    public void ShortNamesMustMatchExactly()
    {
        var screen = new Grounding(["1 U2", "2 Joji"]);

        Assert.True(screen.Contains("U2"));
        Assert.False(screen.Contains("U3"));
    }

    [Fact]
    public void FindsNumbersWrittenWithSeparators()
    {
        Assert.True(Screen.ContainsNumber(43210));
        Assert.False(Screen.ContainsNumber(43211));
    }

    [Fact]
    public void PutsPiecesOnOneLineInRowsFromTopToBottom()
    {
        var rows = ScreenText.Rows([
            new TextPiece("Radiohead", 400, 102, 130, 0.9f),
            new TextPiece("1 Phoebe Bridgers", 20, 100, 128, 0.9f),
            new TextPiece("Top Artists", 20, 40, 70, 0.9f),
            new TextPiece("2 Sigur Rós", 20, 160, 188, 0.9f)
        ]);

        Assert.Equal(new[] { "Top Artists", "1 Phoebe Bridgers   Radiohead", "2 Sigur Rós" }, rows);
    }

    [Fact]
    public void OnlyRealPicturesOfAFairSizeAreRead()
    {
        using var small = new SKBitmap(8, 8);
        using var image = SKImage.FromBitmap(small);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);

        Assert.Null(ScreenOcr.Problem(png.ToArray()));
        Assert.Equal("Only PNG, JPG and WebP pictures can be read.", ScreenOcr.Problem("not a picture"u8.ToArray()));
    }

    [Fact]
    public void TasteMatchScoresSharedArtistsSongsAndGenres()
    {
        var a = Wrapped(["Radiohead", "Björk"], [], ["Alternative", "Pop"]);
        var b = Wrapped(["Doja Cat"], [("Army of Me", "bjork")], ["pop"]);
        var c = Wrapped(["Doja Cat"], [("Paint The Town Red", "Doja Cat")], ["Rap"]);
        var full = Wrapped(["Radiohead"], [("Creep", "Radiohead")], ["Alternative"]);

        var match = TasteMatch.Of(a, b);

        Assert.Equal(new[] { "Björk" }, match.SharedArtists);
        Assert.Equal(new[] { "Pop" }, match.SharedGenres);
        Assert.Equal(55, match.Score);
        Assert.Equal(100, TasteMatch.Of(full, full).Score);
        Assert.Equal(80, TasteMatch.Of(a, a).Score);
        Assert.Equal(0, TasteMatch.Of(a, c).Score);
    }

    private static ScreenshotReadRow Wrapped(string[] artists, (string Title, string Artist)[] songs, string[] genres)
    {
        var read = new ScreenshotReadRow { Kind = ScreenshotKind.Wrapped };
        read.Items.AddRange(artists.Select((name, i) =>
            new ScreenshotItemRow { Kind = ScreenshotItemKind.Artist, Position = i + 1, Name = name }));
        read.Items.AddRange(songs.Select((song, i) =>
            new ScreenshotItemRow { Kind = ScreenshotItemKind.Song, Position = i + 1, Name = song.Title, Artist = song.Artist }));
        read.Items.AddRange(genres.Select((name, i) =>
            new ScreenshotItemRow { Kind = ScreenshotItemKind.Genre, Position = i + 1, Name = name }));
        return read;
    }
}

public sealed class OcrFixture : IDisposable
{
    public ScreenOcr Ocr { get; } = new(Options.Create(new ScreenshotOptions()), TimeProvider.System, NullLogger<ScreenOcr>.Instance);

    public void Dispose() => Ocr.Dispose();
}

public class ScreenOcrTests(OcrFixture fixture) : IClassFixture<OcrFixture>
{
    private IReadOnlyList<string> Read(string name) =>
        fixture.Ocr.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Screenshots", "Fixtures", name)), CancellationToken.None);

    [Fact]
    public void ReadsAPlaylistScreenshot()
    {
        var screen = new Grounding(Read("playlist.png"));

        foreach (var name in new[] { "late night drive", "Motion Sickness", "Phoebe Bridgers", "Weird Fishes/Arpeggi",
                     "Pink + White", "Hoppípolla", "Sigur Rós", "Space Song", "Beach House" })
        {
            Assert.True(screen.Contains(name), name);
        }
    }

    [Fact]
    public void ReadsAWrappedAndKeepsItsColumnsSideBySide()
    {
        var rows = Read("wrapped.png");
        var screen = new Grounding(rows);

        Assert.True(screen.ContainsNumber(43210));
        Assert.Contains(rows, row => row.Contains("Phoebe Bridgers") && row.Contains("Motion Sickness"));

        foreach (var name in new[] { "Your 2026 Wrapped", "Mitski", "My Love Mine All Mine", "Frank Ocean", "Indie Rock" })
        {
            Assert.True(screen.Contains(name), name);
        }
    }
}

public class ScreenshotApiTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    [Fact]
    public async Task ReadingNeedsAnAccount()
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "files", "a.png" } };

        var response = await factory.CreateClient().PostAsync("/api/screenshots", form);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WithoutTheMusicCatalog_ReadingIsClosed()
    {
        var response = await factory.CreateClient().GetAsync("/api/screenshots/status");

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
