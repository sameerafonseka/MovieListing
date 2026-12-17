using MovieListing.Core.Services;

namespace MovieListing.Server;

/// <summary>Web host poster URLs point at the local poster endpoint with a version stamp for cache busting.</summary>
public sealed class ServerPosterUrlProvider : IPosterUrlProvider
{
    public string GetPosterUrl(Guid movieId, string posterFileName, DateTime? version)
    {
        var stamp = version?.Ticks ?? 0;
        return $"/posters/{movieId:D}?v={stamp}";
    }
}
