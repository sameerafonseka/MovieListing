using MovieListing.Core.Services;

namespace MovieListing.Desktop.Services;

/// <summary>
/// Poster URLs use a private virtual host that never leaves the app: the BlazorWebView's
/// WebResourceRequested handler answers them directly from the catalog.
/// </summary>
public sealed class DesktopPosterUrlProvider : IPosterUrlProvider
{
    public const string Host = "posters.movielisting.invalid";

    public string GetPosterUrl(Guid movieId, string posterFileName, DateTime? version)
    {
        var extension = Path.GetExtension(posterFileName);
        if (!string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
        {
            extension = ".jpg";
        }

        var stamp = version?.Ticks ?? 0;
        return $"https://{Host}/posters/{movieId:D}{extension.ToLowerInvariant()}?v={stamp}";
    }
}
