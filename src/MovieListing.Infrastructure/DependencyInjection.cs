using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Persistence;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers the host-agnostic services shared by the Blazor Server and future Hybrid apps.</summary>
    public static IServiceCollection AddMovieListing(this IServiceCollection services, Action<MovieListingOptions> configure)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("MovieListing's local host currently targets Windows.");
        }

        var options = new MovieListingOptions();
        configure(options);
        options.AppDataDirectory = Path.GetFullPath(options.AppDataDirectory);
        Directory.CreateDirectory(options.AppDataDirectory);

        services.AddSingleton(options);
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IMovieFileStore, Storage.MovieFileStore>();
        services.AddSingleton<ILibraryJobService, LibraryJobService>();

        var connectionString = $"Data Source={Path.Combine(options.AppDataDirectory, "catalog.db")};Default Timeout=10";
        services.AddDbContextFactory<MovieListingDbContext>(builder => builder.UseSqlite(connectionString));

        services.AddScoped<ILibraryFolderService, LibraryFolderService>();
        services.AddScoped<IMovieCatalogService, MovieCatalogService>();
        services.AddScoped<IMovieMetadataService, MovieMetadataService>();
        services.AddScoped<IFileSystemService, FileSystemService>();
        services.AddScoped<LibraryScanner>();

        services.AddHttpClient<IOmdbClient, OmdbClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(25);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieListing/1.0 (local movie library)");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        });

        services.AddHttpClient<PosterDownloader>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieListing/1.0 (local movie library)");
        });

        services.AddHttpClient<IFilmsLkPosterFinder, FilmsLkPosterFinder>(client =>
        {
            client.BaseAddress = new Uri("https://www.films.lk/");
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieListing/1.0 (local movie library)");
        });

        return services;
    }

    /// <summary>Creates the local catalog on first launch. Safe to call on every start.</summary>
    public static async Task InitializeMovieListingAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieListingDbContext>>();
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Database.EnsureCreatedAsync(ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);
    }
}
