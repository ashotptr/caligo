using System.Diagnostics;
using Caligo.Api.Screenshots;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Caligo.Api.PdfImport;

public enum PageSource
{
    Text,
    Scanned
}

public sealed record PdfPage(int Number, PageSource Source, IReadOnlyList<string> Lines);

public sealed class PdfProblem(string message) : Exception(message);

public sealed class PdfPages(IScreenOcr ocr, ILogger<PdfPages> log)
{
    public const int MaxPages = 20;

    private const int MinLetters = 30;
    private const double MinReadable = 0.7;
    private const int Dpi = 200;

    public bool Cleanup { get; init; }

    public static bool LooksLikePdf(byte[] file) => file.Length > 5 && file.AsSpan(0, 5).SequenceEqual("%PDF-"u8);

    public async Task<IReadOnlyList<PdfPage>> ReadAsync(byte[] pdf, Func<string, Task> report, CancellationToken cancellationToken)
    {
        using var document = Open(pdf);
        var count = document.NumberOfPages;

        if (count == 0)
        {
            throw new PdfProblem("This PDF has no pages.");
        }

        if (count > MaxPages)
        {
            throw new PdfProblem($"Send a PDF with at most {MaxPages} pages.");
        }

        var pages = new List<PdfPage>(count);

        for (var number = 1; number <= count; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await report($"Reading page {number} of {count}");
            pages.Add(ReadPage(document, pdf, number, cancellationToken));
        }

        return pages;
    }

    private PdfPage ReadPage(PdfDocument document, byte[] pdf, int number, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();

        try
        {
            var page = document.GetPage(number);
            var lines = HasText(page) ? TextLines(page) : null;
            var source = lines is null ? PageSource.Scanned : PageSource.Text;
            lines ??= ScannedLines(pdf, page, number, cancellationToken);

            log.LogInformation(
                "PDF page {Page}: {Source}, {Lines} lines in {Milliseconds} ms", number, source, lines.Count, clock.ElapsedMilliseconds);

            return new PdfPage(number, source, lines);
        }
        catch (Exception e) when (e is not (PdfProblem or OperationCanceledException or OutOfMemoryException))
        {
            log.LogWarning(e, "PDF page {Page} couldn't be read", number);

            throw new PdfProblem($"Page {number} of this PDF can't be read.");
        }
    }

    private static PdfDocument Open(byte[] pdf)
    {
        try
        {
            return PdfDocument.Open(pdf);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new PdfProblem("This PDF can't be opened. It may be locked or damaged.");
        }
    }

    private static bool HasText(Page page)
    {
        var total = 0;
        var readable = 0;
        var letters = 0;

        foreach (var c in page.Letters.SelectMany(letter => letter.Value))
        {
            total++;

            if (char.IsLetterOrDigit(c))
            {
                letters++;
                readable++;
            }
            else if (char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c))
            {
                readable++;
            }
        }

        return letters >= MinLetters && readable >= MinReadable * total;
    }

    private static List<string> TextLines(Page page)
    {
        var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToList();
        var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
        var lines = new List<string>();

        foreach (var block in UnsupervisedReadingOrderDetector.Instance.Get(blocks))
        {
            lines.AddRange(block.TextLines.Select(line => line.Text.Trim()).Where(text => text.Length > 0));
            lines.Add("");
        }

        return lines;
    }

    private List<string> ScannedLines(byte[] pdf, Page page, int number, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            using var picture = Conversion.ToImage(
                pdf, number - 1, options: new RenderOptions(Dpi: DpiFor(page), WithAnnotations: false, BackgroundColor: SKColors.White));
            using var clean = Cleanup ? ImageCleanup.Prepare(picture) : null;

            return Paragraphs(ocr.Read(clean ?? picture, cancellationToken));
        }

        throw new PdfProblem("Scanned pages can't be read here.");
    }

    private static int DpiFor(Page page)
    {
        var limit = 72 * Math.Sqrt(ScreenOcr.MaxPixels / Math.Max(1, page.Width * page.Height));

        return (int)Math.Clamp(limit, 50, Dpi);
    }

    private static List<string> Paragraphs(IReadOnlyList<string> rows)
    {
        var longest = rows.Count == 0 ? 0 : rows.Max(row => row.Trim().Length);
        var lines = new List<string>();

        foreach (var row in rows)
        {
            var text = row.Trim();
            lines.Add(text);

            if (text.Length > 0 && ".!?:".Contains(text[^1]) && text.Length < longest * 0.75)
            {
                lines.Add("");
            }
        }

        lines.Add("");

        return lines;
    }
}
