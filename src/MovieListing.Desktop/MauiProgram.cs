using Microsoft.Extensions.Logging;
using MovieListing.Core.Services;
using MovieListing.Desktop.Services;
using MovieListing.Infrastructure;
using MovieListing.UI.Services;

namespace MovieListing.Desktop;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddMauiBlazorWebView();

        builder.Services.AddMovieListing(options =>
        {
            ApplyEnvironmentOverrides(options);
        });

        // A desktop app has a single view scope for its lifetime (unlike one scope per browser circuit).
        builder.Services.AddSingleton<LibraryViewState>();
        builder.Services.AddSingleton<IPosterUrlProvider, DesktopPosterUrlProvider>();
        builder.Services.AddSingleton<IVideoStreamUrlProvider, DesktopVideoStreamUrlProvider>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        var app = builder.Build();

        // Create/upgrade the catalog before the first page queries it.
        Task.Run(() => app.Services.InitializeMovieListingAsync()).GetAwaiter().GetResult();

        return app;
    }

    private static void ApplyEnvironmentOverrides(MovieListingOptions options)
    {
        var defaultLibraryPath = Environment.GetEnvironmentVariable("MovieListing__DefaultLibraryPath");
        options.DefaultLibraryPath = string.IsNullOrWhiteSpace(defaultLibraryPath) ? @"D:\Films" : defaultLibraryPath;

        var appDataDirectory = Environment.GetEnvironmentVariable("MovieListing__AppDataDirectory");
        if (!string.IsNullOrWhiteSpace(appDataDirectory))
        {
            options.AppDataDirectory = appDataDirectory;
        }

        var omdbBaseUrl = Environment.GetEnvironmentVariable("MovieListing__OmdbBaseUrl");
        if (!string.IsNullOrWhiteSpace(omdbBaseUrl))
        {
            options.OmdbBaseUrl = omdbBaseUrl;
        }
    }
}
