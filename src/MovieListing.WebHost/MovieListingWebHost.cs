using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure;
using MovieListing.UI.Components;
using MovieListing.UI.Services;
using MovieListing.WebHost.Components;

namespace MovieListing.WebHost;

/// <summary>
/// The shared Blazor Server host used by both the standalone web app and the Windows tray app.
/// Keeping the pipeline here means both hosts expose the same pages, posters, videos and playback integration.
/// </summary>
public static class MovieListingWebHost
{
    public static WebApplicationBuilder AddMovieListingWebHost(
        this WebApplicationBuilder builder,
        Action<MovieListingOptions>? configure = null)
    {
        // This is a single-user, local-only app: Kestrel listens on loopback (http://127.0.0.1:5187 by default).
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();

        builder.Services.AddMovieListing(options =>
        {
            builder.Configuration.GetSection("MovieListing").Bind(options);
            configure?.Invoke(options);
        });

        builder.Services.AddScoped<LibraryViewState>();
        builder.Services.AddSingleton<IPosterUrlProvider, WebPosterUrlProvider>();
        builder.Services.AddSingleton<IVideoStreamUrlProvider, WebVideoStreamUrlProvider>();

        return builder;
    }

    /// <summary>Creates/upgrades the catalog and maps the UI, poster and video endpoints.</summary>
    public static async Task<WebApplication> UseMovieListingWebHostAsync(this WebApplication app)
    {
        await app.Services.InitializeMovieListingAsync();

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error", createScopeForErrors: true);
        }

        app.UseAntiforgery();
        app.MapStaticAssets();

        // Posters are streamed from the film folder through a narrow endpoint; raw folder paths are never exposed as static files.
        app.MapGet("/posters/{id:guid}", async (Guid id, HttpContext context, IMovieCatalogService catalog) =>
        {
            var movie = await catalog.GetMovieAsync(id, context.RequestAborted);
            if (movie is null || string.IsNullOrWhiteSpace(movie.PosterFileName))
            {
                return Results.NotFound();
            }

            var folder = Path.GetFullPath(movie.FolderPath);
            var posterPath = Path.GetFullPath(Path.Combine(folder, movie.PosterFileName));
            var folderPrefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;

            if (!posterPath.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(posterPath))
            {
                return Results.NotFound();
            }

            var contentType = posterPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            context.Response.Headers.CacheControl = "private, max-age=300";
            return Results.File(posterPath, contentType);
        }).WithName("MoviePoster");

        // Films are streamed through a narrow endpoint with HTTP range support so the in-app player can seek.
        app.MapGet("/videos/{id:guid}", async (Guid id, HttpContext context, IMovieCatalogService catalog) =>
        {
            var movie = await catalog.GetMovieAsync(id, context.RequestAborted);
            var videoPath = movie is null ? null : VideoFiles.ResolvePlayablePath(movie.FolderPath, movie.VideoFilePath);
            if (videoPath is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "private, no-store";
            return Results.File(videoPath, VideoFiles.GetContentType(videoPath), enableRangeProcessing: true);
        }).WithName("MovieVideo");

        app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode()
            .AddAdditionalAssemblies(typeof(Routes).Assembly);

        return app;
    }
}
