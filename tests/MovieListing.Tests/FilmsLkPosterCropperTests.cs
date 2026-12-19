using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Runtime.Versioning;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class FilmsLkPosterCropperTests
{
    [Fact]
    public void Crop_Removes_White_Footer_From_Jpeg()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1)) return;
        var original = CreatePoster(".jpg");
        var cropped = FilmsLkPosterCropper.CropFooterIfPresent(original, ".jpg");

        using var bitmap = Decode(cropped);
        Assert.Equal(300, bitmap.Width);
        Assert.InRange(bitmap.Height, 425, 430);
        Assert.True(cropped.Length < original.Length);
    }

    [Fact]
    public void Crop_Removes_White_Footer_From_Png()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1)) return;
        var original = CreatePoster(".png");
        var cropped = FilmsLkPosterCropper.CropFooterIfPresent(original, ".png");

        using var bitmap = Decode(cropped);
        Assert.Equal(300, bitmap.Width);
        Assert.Equal(430, bitmap.Height);
    }

    [Fact]
    public void Crop_Leaves_Image_Without_Footer_Untouched()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1)) return;
        var original = CreateSolidPoster();

        var result = FilmsLkPosterCropper.CropFooterIfPresent(original, ".jpg");

        Assert.Equal(original, result);
    }

    [Fact]
    public async Task PosterDownloader_Crops_Only_FilmsLk_Posters()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1)) return;
        var withFooter = CreatePoster(".jpg");
        using var handler = new FixedImageHandler(withFooter);
        var downloader = new PosterDownloader(new HttpClient(handler));

        var filmsLk = await downloader.DownloadAsync("https://www.films.lk/uploads/films/profiles/small/test.jpg");
        using (var bitmap = Decode(filmsLk.Bytes))
        {
            Assert.Equal(300, bitmap.Width);
            Assert.InRange(bitmap.Height, 425, 430);
        }

        var other = await downloader.DownloadAsync("https://posters.test/test.jpg");
        using (var bitmap = Decode(other.Bytes))
        {
            Assert.Equal(300, bitmap.Width);
            Assert.Equal(500, bitmap.Height);
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] CreatePoster(string extension)
    {
        using var bitmap = new Bitmap(300, 500, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.FromArgb(28, 42, 58));
            using (var band = new SolidBrush(Color.FromArgb(175, 95, 35)))
            {
                graphics.FillRectangle(band, 0, 0, 300, 430);
            }

            graphics.FillRectangle(Brushes.White, 0, 430, 300, 70);
            using var dark = new SolidBrush(Color.FromArgb(24, 24, 24));
            graphics.FillRectangle(dark, 28, 443, 122, 18);
            graphics.FillRectangle(dark, 185, 462, 82, 25);
        }

        return Encode(bitmap, extension);
    }

    [SupportedOSPlatform("windows")]
    private static byte[] CreateSolidPoster()
    {
        using var bitmap = new Bitmap(300, 500, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.FromArgb(30, 45, 70));
        }

        return Encode(bitmap, ".jpg");
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Encode(Bitmap bitmap, string extension)
    {
        using var stream = new MemoryStream();
        if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            bitmap.Save(stream, ImageFormat.Png);
        }
        else
        {
            var encoder = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, 95L);
            bitmap.Save(stream, encoder, parameters);
        }

        return stream.ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static Bitmap Decode(byte[] bytes) => new(new MemoryStream(bytes));

    private sealed class FixedImageHandler(byte[] imageBytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new ByteArrayContent(imageBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
