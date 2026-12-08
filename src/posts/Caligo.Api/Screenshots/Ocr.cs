using System.Diagnostics;
using Microsoft.Extensions.Options;
using RapidOcrNet;
using SkiaSharp;

namespace Caligo.Api.Screenshots;

public sealed record TextPiece(string Text, float Left, float Top, float Bottom, float Score);

public interface IScreenOcr
{
    IReadOnlyList<string> Read(byte[] picture, CancellationToken cancellationToken);

    IReadOnlyList<string> Read(SKBitmap picture, CancellationToken cancellationToken);
}

public sealed class ScreenOcr : IScreenOcr, IDisposable
{
    public const long MaxPixels = 16_000_000;

    private const float MinScore = 0.5f;

    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(10);
    private static readonly RapidOcrOptions Options = RapidOcrOptions.Default with { DoAngle = false };

    private readonly object _gate = new();
    private readonly int _threads;
    private readonly TimeProvider _time;
    private readonly ILogger<ScreenOcr> _log;
    private readonly ITimer _release;
    private RapidOcr? _ocr;
    private DateTimeOffset _lastUsed;

    public ScreenOcr(IOptions<ScreenshotOptions> options, TimeProvider time, ILogger<ScreenOcr> log)
    {
        _threads = options.Value.OcrThreads;
        _time = time;
        _log = log;
        _release = time.CreateTimer(_ => ReleaseIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public static string? Problem(byte[] picture)
    {
        using var data = SKData.CreateCopy(picture);
        using var codec = SKCodec.Create(data);

        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
        {
            return "Only PNG, JPG and WebP pictures can be read.";
        }

        return (long)codec.Info.Width * codec.Info.Height > MaxPixels ? "Each picture must be smaller than 16 megapixels." : null;
    }

    public IReadOnlyList<string> Read(byte[] bytes, CancellationToken cancellationToken)
    {
        using var picture = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("The picture could not be decoded.");

        return Read(picture, cancellationToken);
    }

    public IReadOnlyList<string> Read(SKBitmap picture, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        OcrResult result;

        lock (_gate)
        {
            if (_ocr is null)
            {
                _ocr = new RapidOcr();
                _ocr.InitModels(_threads);
            }

            result = _ocr.Detect(picture, Options, cancellationToken);
            _lastUsed = _time.GetUtcNow();
        }

        var pieces = result.TextBlocks
            .Where(block => block.BoxPoints.Length > 0)
            .Select(block => new TextPiece(
                block.Text,
                block.BoxPoints.Min(point => point.X),
                block.BoxPoints.Min(point => point.Y),
                block.BoxPoints.Max(point => point.Y),
                block.CharScores?.Any() == true ? (float)block.CharScores.Average() : 1f))
            .Where(piece => piece.Score >= MinScore);

        var rows = ScreenText.Rows(pieces);

        _log.LogInformation(
            "Screenshot text: {Rows} rows from a {Width}x{Height} picture in {Milliseconds} ms",
            rows.Count, picture.Width, picture.Height, clock.ElapsedMilliseconds);

        return rows;
    }

    private void ReleaseIdle()
    {
        lock (_gate)
        {
            if (_ocr is null || _time.GetUtcNow() - _lastUsed < Idle)
            {
                return;
            }

            _ocr.Dispose();
            _ocr = null;
        }

        _log.LogInformation("Screenshot text models released after {Minutes} idle minutes", Idle.TotalMinutes);
    }

    public void Dispose()
    {
        _release.Dispose();

        lock (_gate)
        {
            _ocr?.Dispose();
            _ocr = null;
        }
    }
}

public static class ScreenText
{
    public static IReadOnlyList<string> Rows(IEnumerable<TextPiece> pieces)
    {
        var rows = new List<List<TextPiece>>();

        foreach (var piece in pieces.Where(p => !string.IsNullOrWhiteSpace(p.Text)).OrderBy(Middle))
        {
            var row = rows.LastOrDefault();

            if (row is not null && Math.Abs(Middle(piece) - row.Average(Middle)) <= row.Average(Height) / 2)
            {
                row.Add(piece);
            }
            else
            {
                rows.Add([piece]);
            }
        }

        return rows
            .Select(row => string.Join("   ", row.OrderBy(p => p.Left).Select(p => p.Text.Trim())))
            .ToList();
    }

    private static float Middle(TextPiece piece) => (piece.Top + piece.Bottom) / 2;

    private static float Height(TextPiece piece) => Math.Max(1, piece.Bottom - piece.Top);
}
