using MovieListing.Core.Services;

namespace MovieListing.Server;

/// <summary>Web host video URLs point at the local range-enabled streaming endpoint.</summary>
public sealed class ServerVideoStreamUrlProvider : IVideoStreamUrlProvider
{
    public string GetVideoStreamUrl(Guid movieId) => $"/videos/{movieId:D}";
}
