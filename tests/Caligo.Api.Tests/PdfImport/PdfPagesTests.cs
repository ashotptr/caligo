using System.Text.Json;
using System.Text.RegularExpressions;
using Caligo.Api.PdfImport;
using Caligo.Api.Tests.Screenshots;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;
using Xunit.Abstractions;

namespace Caligo.Api.Tests.PdfImport;

public class PdfPagesTests(OcrFixture fixture, ITestOutputHelper output) : IClassFixture<OcrFixture>
{
    internal static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "PdfImport", "Fixtures", name));

    private static Task<IReadOnlyList<PdfPage>> ReadAsync(PdfPages reader, byte[] pdf) =>
        reader.ReadAsync(pdf, _ => Task.CompletedTask, CancellationToken.None);

    private PdfPages Reader(bool cleanup = false) => new(fixture.Ocr, NullLogger<PdfPages>.Instance) { Cleanup = cleanup };

    [Fact]
    public async Task A_pdf_with_text_is_read_directly()
    {
        var pages = await ReadAsync(new PdfPages(new FakeOcr("never used"), NullLogger<PdfPages>.Instance), Fixture("article-text.pdf"));

        Assert.Equal(2, pages.Count);
        Assert.All(pages, page => Assert.Equal(PageSource.Text, page.Source));
        Assert.Contains("Running a Small Night Radio", pages[0].Lines);
        Assert.Contains("Keeping It Running", pages[1].Lines);
        Assert.Equal(1.0, Accuracy(pages));
    }

    [Fact]
    public async Task A_scanned_pdf_is_rendered_and_read_with_ocr()
    {
        var pdf = Fixture("article-scanned.pdf");

        var plain = await ReadAsync(Reader(), pdf);
        var cleaned = await ReadAsync(Reader(cleanup: true), pdf);

        output.WriteLine($"Words read right: {Accuracy(plain):P1} as rendered, {Accuracy(cleaned):P1} with cleanup");

        Assert.Equal(2, plain.Count);
        Assert.All(plain, page => Assert.Equal(PageSource.Scanned, page.Source));
        Assert.True(Accuracy(plain) >= 0.97, $"Only {Accuracy(plain):P1} of the words were read right");
        Assert.True(Accuracy(plain) >= Accuracy(cleaned), "Cleanup now reads better, so it should be switched on");
    }

    [Fact]
    public async Task A_damaged_pdf_is_refused()
    {
        await Assert.ThrowsAsync<PdfProblem>(() => ReadAsync(Reader(), "%PDF-1.7\nnot really a pdf\n"u8.ToArray()));
    }

    [Fact]
    public async Task A_pdf_with_too_many_pages_is_refused()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        for (var number = 1; number <= PdfPages.MaxPages + 1; number++)
        {
            builder.AddPage(PageSize.A4).AddText($"Page {number}", 12, new PdfPoint(72, 720), font);
        }

        var problem = await Assert.ThrowsAsync<PdfProblem>(() => ReadAsync(Reader(), builder.Build()));

        Assert.Equal("Send a PDF with at most 20 pages.", problem.Message);
    }

    [Fact]
    public void Only_files_that_start_like_a_pdf_are_taken()
    {
        Assert.True(PdfPages.LooksLikePdf(Fixture("article-text.pdf")));
        Assert.False(PdfPages.LooksLikePdf("<html>%PDF-</html>"u8.ToArray()));
    }

    private static double Accuracy(IReadOnlyList<PdfPage> pages)
    {
        using var expected = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "PdfImport", "Fixtures", "article.expected.json")));

        var known = Words(expected.RootElement.GetProperty("text").GetString()!);
        var read = Words(string.Join(' ', pages.SelectMany(page => page.Lines)))
            .GroupBy(word => word)
            .ToDictionary(group => group.Key, group => group.Count());

        var right = 0;

        foreach (var word in known)
        {
            if (read.TryGetValue(word, out var left) && left > 0)
            {
                right++;
                read[word] = left - 1;
            }
        }

        return (double)right / known.Count;
    }

    private static List<string> Words(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(match => match.Value).ToList();
}
