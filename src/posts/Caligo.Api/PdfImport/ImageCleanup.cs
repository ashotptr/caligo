using Caligo.Api.Screenshots;
using SkiaSharp;

namespace Caligo.Api.PdfImport;

public static class ImageCleanup
{
    private const int MinShortSide = 1000;
    private const double Dark = 0.02;
    private const double Light = 0.98;

    public static SKBitmap Prepare(SKBitmap picture)
    {
        using var gray = picture.Copy(SKColorType.Gray8) ?? throw new PdfProblem("A page couldn't be prepared for reading.");
        Stretch(gray);

        using var larger = Enlarge(gray);

        return (larger ?? gray).Copy(SKColorType.Bgra8888) ?? throw new PdfProblem("A page couldn't be prepared for reading.");
    }

    private static void Stretch(SKBitmap gray)
    {
        var pixels = gray.GetPixelSpan();
        var counts = new int[256];

        foreach (var value in pixels)
        {
            counts[value]++;
        }

        var low = Level(counts, pixels.Length * Dark);
        var high = Level(counts, pixels.Length * Light);

        if (high - low < 16)
        {
            return;
        }

        var map = new byte[256];

        for (var value = 0; value < map.Length; value++)
        {
            map[value] = (byte)Math.Clamp((value - low) * 255 / (high - low), 0, 255);
        }

        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = map[pixels[i]];
        }
    }

    private static int Level(int[] counts, double target)
    {
        var seen = 0L;

        for (var value = 0; value < counts.Length; value++)
        {
            seen += counts[value];

            if (seen >= target)
            {
                return value;
            }
        }

        return counts.Length - 1;
    }

    private static SKBitmap? Enlarge(SKBitmap gray)
    {
        if (Math.Min(gray.Width, gray.Height) >= MinShortSide || (long)gray.Width * gray.Height * 4 > ScreenOcr.MaxPixels)
        {
            return null;
        }

        return gray.Resize(
            new SKImageInfo(gray.Width * 2, gray.Height * 2, SKColorType.Gray8, SKAlphaType.Opaque),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
    }
}
