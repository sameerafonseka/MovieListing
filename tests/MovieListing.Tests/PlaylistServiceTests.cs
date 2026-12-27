using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure;
using MovieListing.Infrastructure.Persistence;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class PlaylistServiceTests
{
    private const string BallerinaFolder = "Ballerina (2025) [1080p] [BluRay] [5.1] [YTS.MX]";
    private const string BallerinaVideo = "Ballerina.2025.1080p.BluRay.x264.AAC5.1-[YTS.MX].mp4";

    [Fact]
    public async Task Playlists_Can_Be_Created_Renamed_Deleted_And_Films_Toggled()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddLibraryFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var playlists = scope.ServiceProvider.GetRequiredService<IPlaylistService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;

            await Assert.ThrowsAsync<InvalidOperationException>(() => playlists.CreatePlaylistAsync("  "));
            await Assert.ThrowsAsync<InvalidOperationException>(() => playlists.CreatePlaylistAsync(new string('x', 101)));

            var created = await playlists.CreatePlaylistAsync("Family Night");
            Assert.Equal("Family Night", created.Name);
            Assert.Equal(0, created.MovieCount);
            await Assert.ThrowsAsync<InvalidOperationException>(() => playlists.CreatePlaylistAsync("family night"));
            Assert.Single(await playlists.GetPlaylistsAsync());

            // Add is idempotent for the same film folder.
            Assert.True(await playlists.AddMovieAsync(created.Id, movieId));
            Assert.False(await playlists.AddMovieAsync(created.Id, movieId));
            Assert.Equal([created.Id], await playlists.GetMoviePlaylistIdsAsync(movieId));
            Assert.Equal(1, (await playlists.GetPlaylistAsync(created.Id))!.MovieCount);

            var renamed = await playlists.RenamePlaylistAsync(created.Id, "Weekend");
            Assert.NotNull(renamed);
            Assert.Equal("Weekend", renamed!.Name);
            Assert.Null(await playlists.RenamePlaylistAsync(Guid.NewGuid(), "Missing"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => playlists.RenamePlaylistAsync(created.Id, ""));

            Assert.True(await playlists.RemoveMovieAsync(created.Id, movieId));
            Assert.False(await playlists.RemoveMovieAsync(created.Id, movieId));
            Assert.Empty(await playlists.GetMoviePlaylistIdsAsync(movieId));
            Assert.Equal(0, (await playlists.GetPlaylistAsync(created.Id))!.MovieCount);

            Assert.True(await playlists.AddMovieAsync(created.Id, movieId));
            await playlists.DeletePlaylistAsync(created.Id);
            Assert.Null(await playlists.GetPlaylistAsync(created.Id));
            Assert.Empty(await playlists.GetMoviePlaylistIdsAsync(movieId));
            await playlists.DeletePlaylistAsync(created.Id);
        }

        // Deleting a playlist never removes films from the catalog or files from disk.
        Assert.True(File.Exists(Path.Combine(folder, BallerinaVideo)));
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            Assert.Equal(1, (await catalog.SearchAsync(new MovieQuery())).TotalCount);
        }
    }

    [Fact]
    public async Task Playlist_Scope_Supports_Library_Style_Filters_Sort_Stats_And_Genres()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Poster Clash (2023)", "Poster Clash.2023.mp4");
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Visal Adare (2024)", "Visal Adare.2024.mp4");

        Guid libraryAId;
        Guid libraryBId;
        using (var scope = app.Services.CreateScope())
        {
            var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
            var libraryA = await libraries.CreateLibraryAsync("Library A");
            var libraryB = await libraries.CreateLibraryAsync("Library B");
            libraryAId = libraryA.Id;
            libraryBId = libraryB.Id;
            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            await folders.AddFolderAsync(libraryAId, app.LibraryDirectory);
            await folders.AddFolderAsync(libraryBId, app.LibraryDirectory);
        }

        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var playlists = scope.ServiceProvider.GetRequiredService<IPlaylistService>();
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

            // Fetch the two films that will be added to the playlist. The third stays out.
            var allMovies = await catalog.SearchAsync(new MovieQuery());
            Assert.Equal(3, allMovies.TotalCount);
            var ballerina = Assert.Single(allMovies.Items, m => m.Title == "Ballerina");
            var posterClash = Assert.Single(allMovies.Items, m => m.Title == "Poster Clash");
            Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(ballerina.Id, force: true)).Outcome);
            Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(posterClash.Id, force: true)).Outcome);

            var playlist = await playlists.CreatePlaylistAsync("Favourites");
            Assert.True(await playlists.AddMovieAsync(playlist.Id, ballerina.Id));
            Assert.True(await playlists.AddMovieAsync(playlist.Id, posterClash.Id));

            // Both films are indexed in two libraries, but the playlist lists each film once.
            var scoped = await catalog.SearchAsync(new MovieQuery { PlaylistId = playlist.Id });
            Assert.Equal(2, scoped.TotalCount);
            Assert.Equal(2, scoped.LibraryCount);
            Assert.Equal(["Ballerina", "Poster Clash"], scoped.Items.Select(m => m.Title).OrderBy(t => t).ToArray());

            var byRating = await catalog.SearchAsync(new MovieQuery { PlaylistId = playlist.Id, MinImdbRating = 7.0 });
            Assert.Equal("Poster Clash", Assert.Single(byRating.Items).Title);

            var byGenre = await catalog.SearchAsync(new MovieQuery { PlaylistId = playlist.Id, Genres = ["Action"] });
            Assert.Equal("Ballerina", Assert.Single(byGenre.Items).Title);

            var bySearch = await catalog.SearchAsync(new MovieQuery { PlaylistId = playlist.Id, Search = "clash" });
            Assert.Equal("Poster Clash", Assert.Single(bySearch.Items).Title);

            var sorted = await catalog.SearchAsync(new MovieQuery { PlaylistId = playlist.Id, Sort = MovieSort.ImdbDesc });
            Assert.Equal(["Poster Clash", "Ballerina"], sorted.Items.Select(m => m.Title).ToArray());

            var stats = await catalog.GetStatsAsync(null, playlist.Id);
            Assert.Equal(2, stats.TotalMovies);
            Assert.Equal(2, stats.Matched);
            Assert.Equal(7.35, stats.AverageImdb!.Value, 3);
            Assert.Equal(0, stats.FolderCount);
            Assert.Null(stats.LastScanUtc);

            var genres = await catalog.GetGenresAsync(null, playlist.Id);
            Assert.Equal(["Action", "Comedy", "Thriller"], genres);

            // Removing one film from the index hides it from the playlist and its counts.
            Assert.True(await catalog.RemoveMovieAsync(ballerina.Id));
            var afterRemove = await catalog.SearchAsync(new MovieQuery { PlaylistId = playlist.Id });
            Assert.Equal("Poster Clash", Assert.Single(afterRemove.Items).Title);
            Assert.Equal(1, (await catalog.GetStatsAsync(null, playlist.Id)).TotalMovies);
            Assert.Equal(1, (await playlists.GetPlaylistAsync(playlist.Id))!.MovieCount);
            Assert.Equal(2, (await catalog.SearchAsync(new MovieQuery { LibraryId = libraryAId })).TotalCount);
            Assert.Equal(2, (await catalog.SearchAsync(new MovieQuery { LibraryId = libraryBId })).TotalCount);

            // The playlist remembers the film folder, so a rescan that re-adds it restores the entry.
            await ScanAsync(app);
            var afterRescan = await catalog.SearchAsync(new MovieQuery { PlaylistId = playlist.Id });
            Assert.Equal(2, afterRescan.TotalCount);
            Assert.Equal(2, (await playlists.GetPlaylistAsync(playlist.Id))!.MovieCount);
        }
    }

    [Fact]
    public async Task Existing_Catalog_Without_Playlist_Tables_Is_Upgraded_On_Start()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);

        using (var scope = app.Services.CreateScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieListingDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS \"PlaylistItems\"; DROP TABLE IF EXISTS \"Playlists\";");
        }

        await app.Services.InitializeMovieListingAsync();

        using (var scope = app.Services.CreateScope())
        {
            var playlists = scope.ServiceProvider.GetRequiredService<IPlaylistService>();
            var created = await playlists.CreatePlaylistAsync("Upgrade Test");
            Assert.Equal("Upgrade Test", created.Name);
            Assert.Single(await playlists.GetPlaylistsAsync());
        }
    }

    private static async Task AddLibraryFolderAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        var library = (await scope.ServiceProvider.GetRequiredService<ILibraryService>().GetLibrariesAsync()).FirstOrDefault()
            ?? await scope.ServiceProvider.GetRequiredService<ILibraryService>().CreateLibraryAsync("Movies");
        await scope.ServiceProvider.GetRequiredService<ILibraryFolderService>().AddFolderAsync(library.Id, app.LibraryDirectory);
    }

    private static async Task<ScanSummary> ScanAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
    }
}
