using MovieListing.Core.Services;

namespace MovieListing.Desktop.Services;

/// <summary>
/// Video URLs use a private virtual host that never leaves the app: the BlazorWebView's
/// WebResourceRequested handler answers them directly from the catalog and film folder.
/// </summary>
public sealed class DesktopVideoStreamUrlProvider : IVideoStreamUrlProvider
{
    public const string Host = "videos.movielisting.invalid";

    public string GetVideoStreamUrl(Guid movieId) => $"https://{Host}/videos/{movieId:D}";
}
