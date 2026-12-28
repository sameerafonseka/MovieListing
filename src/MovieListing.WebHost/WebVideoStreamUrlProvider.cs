using MovieListing.Core.Services;

namespace MovieListing.WebHost;

/// <summary>Web host video URLs point at the local range-enabled streaming endpoint.</summary>
public sealed class WebVideoStreamUrlProvider : IVideoStreamUrlProvider
{
    public string GetVideoStreamUrl(Guid movieId) => $"/videos/{movieId:D}";
}
