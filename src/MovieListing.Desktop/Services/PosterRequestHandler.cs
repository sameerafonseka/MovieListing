using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MovieListing.Core.Services;

namespace MovieListing.Desktop.Services;

/// <summary>
/// Answers poster requests from the BlazorWebView in-process, mirroring the web host's
/// /posters/{id} endpoint without exposing film folder paths as static files.
/// </summary>
public sealed class PosterRequestHandler
{
    private readonly IServiceProvider _services;
    private readonly ILogger<PosterRequestHandler> _logger;

    public PosterRequestHandler(IServiceProvider services)
    {
        _services = services;
        _logger = services.GetService<ILogger<PosterRequestHandler>>() ?? NullLogger<PosterRequestHandler>.Instance;
    }

    public void Handle(WebViewWebResourceRequestedEventArgs e)
    {
        if (!e.Uri.Host.Equals(DesktopPosterUrlProvider.Host, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        e.Handled = true;

        var path = e.Uri.AbsolutePath;
        var idText = Path.GetFileNameWithoutExtension(path);
        if (!path.StartsWith("/posters/", StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(idText, out var movieId))
        {
            e.SetResponse(404, "Not Found");
            return;
        }

        var isPng = string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase);
        var contentType = isPng ? "image/png" : "image/jpeg";
        e.SetResponse(200, "OK", contentType, OpenPosterAsync(movieId));
    }

    private async Task<Stream?> OpenPosterAsync(Guid movieId)
    {
        try
        {
            await using var scope = _services.CreateAsyncScope();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movie = await catalog.GetMovieAsync(movieId);
            if (movie is null || string.IsNullOrWhiteSpace(movie.PosterFileName))
            {
                return Stream.Null;
            }

            var folder = Path.GetFullPath(movie.FolderPath);
            var posterPath = Path.GetFullPath(Path.Combine(folder, movie.PosterFileName));
            var folderPrefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;

            if (!posterPath.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(posterPath))
            {
                return Stream.Null;
            }

            return new FileStream(
                posterPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load the poster for movie {MovieId}.", movieId);
            return Stream.Null;
        }
    }
}
