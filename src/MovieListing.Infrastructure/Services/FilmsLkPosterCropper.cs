using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MovieListing.Infrastructure.Services;

/// <summary>
/// Removes the white films.lk branding footer from films.lk poster images before they are saved.
/// Leaves images without a detectable footer untouched.
/// </summary>
[SupportedOSPlatform("windows")]
public static class FilmsLkPosterCropper
{
    private const double FooterMinWhiteFraction = 0.12;
    private const double FooterMinAverageLuminance = 120;
    private const double MinFooterHeightFraction = 0.04;
    private const double MaxFooterHeightFraction = 0.22;

    public static byte[] CropFooterIfPresent(byte[] imageBytes, string extension)
    {
        try
        {
            using var input = new MemoryStream(imageBytes);
            using var source = new Bitmap(input);
            if (source.Width < 50 || source.Height < 100)
            {
                return imageBytes;
            }

            var footerTop = FindFooterTop(source);
            if (footerTop <= 0)
            {
                return imageBytes;
            }

            using var cropped = new Bitmap(source.Width, footerTop, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(cropped))
            {
                graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                graphics.DrawImage(source, new Rectangle(0, 0, cropped.Width, cropped.Height), 0, 0, cropped.Width, cropped.Height, GraphicsUnit.Pixel);
            }

            using var output = new MemoryStream();
            if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                cropped.Save(output, ImageFormat.Png);
            }
            else
            {
                SaveJpeg(cropped, output);
            }

            return output.ToArray();
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or IOException or OutOfMemoryException)
        {
            return imageBytes;
        }
    }

    private static int FindFooterTop(Bitmap source)
    {
        var width = source.Width;
        var height = source.Height;
        var minFooterHeight = Math.Max(8, (int)Math.Floor(height * MinFooterHeightFraction));
        var maxFooterHeight = Math.Max(minFooterHeight + 1, (int)Math.Ceiling(height * MaxFooterHeightFraction));

        var footerTop = height;
        var scanned = 0;
        while (scanned < maxFooterHeight && footerTop > 0)
        {
            var y = footerTop - 1;
            if (!IsFooterRow(source, y, width))
            {
                break;
            }

            footerTop--;
            scanned++;
        }

        var footerHeight = height - footerTop;
        if (footerHeight < minFooterHeight || footerHeight > maxFooterHeight)
        {
            return -1;
        }

        return footerTop;
    }

    private static bool IsFooterRow(Bitmap source, int y, int width)
    {
        var nearWhite = 0;
        var luminance = 0.0;
        for (var x = 0; x < width; x++)
        {
            var color = source.GetPixel(x, y);
            if (color.R >= 235 && color.G >= 235 && color.B >= 235)
            {
                nearWhite++;
            }

            luminance += 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
        }

        var whiteFraction = (double)nearWhite / width;
        var averageLuminance = luminance / width;
        return whiteFraction >= FooterMinWhiteFraction && averageLuminance >= FooterMinAverageLuminance;
    }

    private static void SaveJpeg(Image image, Stream output)
    {
        var encoder = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);
        if (encoder is null)
        {
            image.Save(output, ImageFormat.Jpeg);
            return;
        }

        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
        image.Save(output, encoder, parameters);
    }
}
