using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Services;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class ImdbLinkMatchTests
{
    private const string PagePath = "/kasi-Sinhala-film-9999.html";
    private const string FilmsLkPosterUrl = "https://posters.test/kasi-filmslk.jpg";
    private const string ImdbPosterUrl = "https://posters.test/imdb-kasi.jpg";
    private const string ImdbId = "tt1111111";
    private const string KasiFolder = "Kasi - කසී (2025)";

    private static byte[] DistinctJpeg(byte marker)
    {
        var bytes = (byte[])StubPosterHandler.JpegBytes.Clone();
        bytes[10] = marker;
        return bytes;
    }

    [Fact]
    public async Task FilmsLk_Match_With_Imdb_Link_Uses_Imdb_Poster_And_Saves_Imdb_Id()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = SetupKasi(app);
        await AddFolderAsync(app);
        await ScanAsync(app);

        var imdbBytes = DistinctJpeg(0x42);
        app.Imdb.Facts[ImdbId] = new ImdbTitleFacts(ImdbPosterUrl, 7.4, 1500);
        app.PosterHandler.Bodies[ImdbPosterUrl] = imdbBytes;

        var movieId = await SingleMovieIdAsync(app);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var applied = await metadata.FetchAsync(
            movieId, force: true, MetadataSource.FilmsLk, PagePath, "https://www.imdb.com/title/tt1111111/");
        Assert.Equal(FetchOutcome.Matched, applied.Outcome);
        Assert.Contains("films.lk", applied.Message);
        Assert.Contains("Poster saved from IMDb", applied.Notice ?? string.Empty);
        Assert.Equal(1, app.FilmsLk.MovieDetailCalls);

        var movie = await catalog.GetMovieAsync(movieId);
        Assert.NotNull(movie);
        Assert.Equal("films.lk", movie!.Source);
        Assert.Equal(PagePath, movie.SourceId);
        Assert.Equal("Kasi", movie.Title);
        Assert.Equal("Plot from films.lk.", movie.Plot);
        Assert.Equal("Nimal Perera", movie.Director);
        Assert.Equal("Kamal Silva", movie.Writers);
        Assert.Equal("Actor One, Actor Two", movie.Actors);
        Assert.Equal(["Drama"], movie.MovieGenres.Select(g => g.Name).ToArray());
        Assert.Equal("Sinhala", movie.Language);
        Assert.Equal("Sri Lanka", movie.Country);
        Assert.Equal(ImdbId, movie.ImdbId);
        Assert.Equal(7.4, movie.ImdbRating);
        Assert.Equal(1500, movie.ImdbVotes);
        Assert.Equal("poster.jpg", movie.PosterFileName);

        // Both source links are available on the film page when both the films.lk page and IMDb ID are saved.
        Assert.Equal("https://www.films.lk" + PagePath,
            MetadataSources.GetSourceUrl(MetadataSource.FilmsLk, movie.SourceId, movie.ImdbId));
        Assert.Equal("https://www.imdb.com/title/tt1111111/", ImdbReference.GetTitleUrl(movie.ImdbId!));

        Assert.Equal(imdbBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Contains(ImdbPosterUrl, app.PosterHandler.RequestedUrls);
        Assert.DoesNotContain(FilmsLkPosterUrl, app.PosterHandler.RequestedUrls);

        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal("Plot from films.lk.", nfo!.Plot);
        Assert.Equal("Nimal Perera", nfo.Director);
        Assert.Equal("Actor One, Actor Two", nfo.Actors);
        Assert.Equal(ImdbId, nfo.ImdbId);
        Assert.Null(nfo.TmdbId);

        var state = new MovieFileStore().ReadState(folder);
        Assert.Equal("films.lk", state.Source);
        Assert.Equal(PagePath, state.SourceId);
        Assert.Equal(ImdbId, state.ImdbId);
        Assert.Equal("poster.jpg", state.PosterFileName);
    }

    [Fact]
    public async Task FilmsLk_Match_With_Imdb_Id_Uses_Imdb_Title_Poster_When_Facts_Has_None()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = SetupKasi(app);
        await AddFolderAsync(app);
        await ScanAsync(app);

        // No title-facts poster, but the IMDb title record has one (the same fallback used for pasted IMDb IDs).
        const string imdbId = "tt2222222";
        const string titlePosterUrl = "https://posters.test/imdb-title-poster.jpg";
        var imdbBytes = DistinctJpeg(0x43);
        app.Imdb.Facts[imdbId] = new ImdbTitleFacts(null, 7.1, 900);
        app.ImdbTitles.Titles[imdbId] = new ImdbTitle
        {
            ImdbId = imdbId,
            Title = "Kasi",
            Year = 2025,
            PosterUrl = titlePosterUrl
        };
        app.PosterHandler.Bodies[titlePosterUrl] = imdbBytes;

        var movieId = await SingleMovieIdAsync(app);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var applied = await metadata.FetchAsync(movieId, force: true, MetadataSource.FilmsLk, PagePath, imdbId);
        Assert.Equal(FetchOutcome.Matched, applied.Outcome);
        Assert.Contains("Poster saved from IMDb", applied.Notice ?? string.Empty);

        var movie = await catalog.GetMovieAsync(movieId);
        Assert.Equal("films.lk", movie!.Source);
        Assert.Equal("Plot from films.lk.", movie.Plot);
        Assert.Equal(imdbId, movie.ImdbId);
        Assert.Equal(imdbBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Contains(titlePosterUrl, app.PosterHandler.RequestedUrls);
        Assert.DoesNotContain(FilmsLkPosterUrl, app.PosterHandler.RequestedUrls);
        Assert.Equal(imdbId, NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"))!.ImdbId);
    }

    [Fact]
    public async Task FilmsLk_Match_With_Imdb_Link_Falls_Back_To_FilmsLk_Poster_When_Imdb_Has_No_Poster()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = SetupKasi(app);
        await AddFolderAsync(app);
        await ScanAsync(app);

        const string imdbId = "tt3333333";
        app.Imdb.Facts[imdbId] = new ImdbTitleFacts(null, 6.8, 500);

        var movieId = await SingleMovieIdAsync(app);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var applied = await metadata.FetchAsync(movieId, force: true, MetadataSource.FilmsLk, PagePath, "tt3333333");
        Assert.Equal(FetchOutcome.Matched, applied.Outcome);
        Assert.Contains("IMDb has no poster", applied.Notice ?? string.Empty);
        Assert.Contains("The films.lk poster was saved instead", applied.Notice ?? string.Empty);

        var movie = await catalog.GetMovieAsync(movieId);
        Assert.Equal("films.lk", movie!.Source);
        Assert.Equal("Plot from films.lk.", movie.Plot);
        Assert.Equal(imdbId, movie.ImdbId);
        Assert.Equal(6.8, movie.ImdbRating);
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Contains(FilmsLkPosterUrl, app.PosterHandler.RequestedUrls);
        var state = new MovieFileStore().ReadState(folder);
        Assert.Equal("films.lk", state.Source);
        Assert.Equal(imdbId, state.ImdbId);
        Assert.Equal(imdbId, NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"))!.ImdbId);
    }

    [Fact]
    public async Task FilmsLk_Match_With_Imdb_Link_Falls_Back_When_The_Imdb_Poster_Fails_To_Download()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = SetupKasi(app);
        await AddFolderAsync(app);
        await ScanAsync(app);

        const string imdbId = "tt4444444";
        // Not on posters.test, so the stub answers 404 and the poster download fails.
        app.Imdb.Facts[imdbId] = new ImdbTitleFacts("https://images.example.test/missing.jpg", 7.0, 100);

        var movieId = await SingleMovieIdAsync(app);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var applied = await metadata.FetchAsync(movieId, force: true, MetadataSource.FilmsLk, PagePath, imdbId);
        Assert.Equal(FetchOutcome.Matched, applied.Outcome);
        Assert.Contains("The IMDb poster could not be downloaded", applied.Notice ?? string.Empty);
        Assert.Contains("The films.lk poster was saved instead", applied.Notice ?? string.Empty);

        var movie = await catalog.GetMovieAsync(movieId);
        Assert.Equal("films.lk", movie!.Source);
        Assert.Equal("Plot from films.lk.", movie.Plot);
        Assert.Equal(imdbId, movie.ImdbId);
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Contains(FilmsLkPosterUrl, app.PosterHandler.RequestedUrls);
    }

    [Fact]
    public async Task FilmsLk_Refresh_Keeps_Imdb_Poster_From_The_Saved_Imdb_Id()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = SetupKasi(app);
        await AddFolderAsync(app);
        await ScanAsync(app);

        var imdbBytes = DistinctJpeg(0x44);
        app.Imdb.Facts[ImdbId] = new ImdbTitleFacts(ImdbPosterUrl, 7.4, 1500);
        app.PosterHandler.Bodies[ImdbPosterUrl] = imdbBytes;

        var movieId = await SingleMovieIdAsync(app);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var first = await metadata.FetchAsync(movieId, force: true, MetadataSource.FilmsLk, PagePath, ImdbId);
        Assert.Equal(FetchOutcome.Matched, first.Outcome);
        Assert.Equal(1, app.FilmsLk.MovieDetailCalls);

        // Refreshing re-reads films.lk text and still takes the poster from the saved IMDb ID.
        app.FilmsLk.Movies[PagePath] = MovieWith(plot: "Updated films.lk plot.", posterUrl: "https://posters.test/kasi-new-filmslk.jpg");
        var refreshed = await metadata.FetchAsync(movieId, force: true);
        Assert.Equal(FetchOutcome.Matched, refreshed.Outcome);
        Assert.Contains("Poster saved from IMDb", refreshed.Notice ?? string.Empty);
        Assert.Equal(2, app.FilmsLk.MovieDetailCalls);

        var afterRefresh = await catalog.GetMovieAsync(movieId);
        Assert.Equal("Updated films.lk plot.", afterRefresh!.Plot);
        Assert.Equal("films.lk", afterRefresh.Source);
        Assert.Equal(PagePath, afterRefresh.SourceId);
        Assert.Equal(ImdbId, afterRefresh.ImdbId);
        Assert.Equal(imdbBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Equal(2, app.PosterHandler.RequestedUrls.Count(u => u == ImdbPosterUrl));
        Assert.DoesNotContain("https://posters.test/kasi-new-filmslk.jpg", app.PosterHandler.RequestedUrls);
        Assert.Equal("Updated films.lk plot.", NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"))!.Plot);

        // If IMDb stops offering the poster, the films.lk poster is used but the IMDb ID (and both links) stay.
        app.Imdb.Facts.Remove(ImdbId);
        app.FilmsLk.Movies[PagePath] = MovieWith(plot: "Third plot from films.lk.");
        var fallback = await metadata.FetchAsync(movieId, force: true);
        Assert.Equal(FetchOutcome.Matched, fallback.Outcome);
        Assert.Contains("IMDb has no poster", fallback.Notice ?? string.Empty);
        var afterFallback = await catalog.GetMovieAsync(movieId);
        Assert.Equal("Third plot from films.lk.", afterFallback!.Plot);
        Assert.Equal(ImdbId, afterFallback.ImdbId);
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Equal(ImdbId, NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"))!.ImdbId);
        Assert.Equal("https://www.imdb.com/title/tt1111111/", ImdbReference.GetTitleUrl(afterFallback.ImdbId!));
        Assert.Equal("https://www.films.lk" + PagePath,
            MetadataSources.GetSourceUrl(MetadataSource.FilmsLk, afterFallback.SourceId, afterFallback.ImdbId));

        // When IMDb has the poster again, the next refresh picks it up again.
        app.Imdb.Facts[ImdbId] = new ImdbTitleFacts(ImdbPosterUrl, 7.4, 1500);
        app.FilmsLk.Movies[PagePath] = MovieWith(plot: "Fourth plot from films.lk.");
        var recovered = await metadata.FetchAsync(movieId, force: true);
        Assert.Equal(FetchOutcome.Matched, recovered.Outcome);
        Assert.Equal(imdbBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Equal(ImdbId, (await catalog.GetMovieAsync(movieId))!.ImdbId);
    }

    [Fact]
    public async Task Invalid_Imdb_Link_Fails_Without_Changing_The_Film()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = SetupKasi(app);
        await AddFolderAsync(app);
        await ScanAsync(app);

        var movieId = await SingleMovieIdAsync(app);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var failed = await metadata.FetchAsync(movieId, force: true, MetadataSource.FilmsLk, PagePath, "not an imdb link");
        Assert.Equal(FetchOutcome.Failed, failed.Outcome);
        Assert.Contains("IMDb", failed.Message);

        var movie = await catalog.GetMovieAsync(movieId);
        Assert.Equal(MetadataState.NotFetched, movie!.State);
        Assert.Null(movie.ImdbId);
        Assert.Null(movie.Source);
        Assert.Equal(0, app.FilmsLk.MovieDetailCalls);
        Assert.False(File.Exists(Path.Combine(folder, "movie.nfo")));
        Assert.False(File.Exists(Path.Combine(folder, "poster.jpg")));
    }

    private static string SetupKasi(TestApp app)
    {
        app.FilmsLk.Movies[PagePath] = MovieWith();
        return TestApp.CreateMovieFolder(app.LibraryDirectory, KasiFolder, KasiFolder + ".mp4");
    }

    private static FilmsLkMovie MovieWith(string? plot = null, string? posterUrl = null) => new(
        "Kasi",
        "කසී",
        2025,
        new DateOnly(2025, 1, 10),
        105,
        posterUrl ?? FilmsLkPosterUrl,
        ["Drama"],
        plot ?? "Plot from films.lk.",
        "Nimal Perera",
        "Kamal Silva",
        "Actor One, Actor Two",
        "Sinhala",
        "Sri Lanka",
        PagePath);

    private static async Task AddFolderAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
        var library = (await libraries.GetLibrariesAsync()).FirstOrDefault()
            ?? await libraries.CreateLibraryAsync("Movies");
        await scope.ServiceProvider.GetRequiredService<ILibraryFolderService>().AddFolderAsync(library.Id, app.LibraryDirectory);
    }

    private static async Task ScanAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
    }

    private static async Task<Guid> SingleMovieIdAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        return Assert.Single((await catalog.SearchAsync(new MovieQuery())).Items).Id;
    }
}
