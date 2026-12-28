using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class PathMapperTests
{
    [Fact]
    public void Maps_Between_Canonical_Catalog_Path_And_Local_Path()
    {
        var localRoot = Path.Combine(Path.GetTempPath(), "MovieListingTests", "films");
        var mapper = new PathMapper(new MovieListingOptions { PathMappings = [$@"D:\Films={localRoot}"] });

        var local = mapper.ToPhysical(@"D:\Films\Ballerina (2025)\Ballerina.2025.mp4");

        var expected = Path.GetFullPath(Path.Combine(localRoot, "Ballerina (2025)", "Ballerina.2025.mp4"));
        Assert.Equal(expected, local, ignoreCase: true);
        Assert.Equal(@"D:\Films\Ballerina (2025)\Ballerina.2025.mp4", mapper.ToCanonical(local));
        Assert.Equal(@"D:\Films", mapper.ToCanonical(@"D:\Films"));
        Assert.Equal(Path.GetFullPath(localRoot), mapper.ToPhysical(@"d:\films"), ignoreCase: true);
    }

    [Fact]
    public void Mapping_Only_Matches_Whole_Folder_Names_And_Prefers_The_Longest_Prefix()
    {
        var localRoot = Path.Combine(Path.GetTempPath(), "MovieListingTests", "films");
        var local4k = Path.Combine(Path.GetTempPath(), "MovieListingTests", "films-4k");
        var mapper = new PathMapper(new MovieListingOptions
        {
            PathMappings = [$@"D:\Films={localRoot}", $@"D:\Films\4K={local4k}"]
        });

        Assert.Equal(Path.GetFullPath(Path.Combine(local4k, "Film.mkv")), mapper.ToPhysical(@"D:\Films\4K\Film.mkv"), ignoreCase: true);
        Assert.Equal(@"D:\Films2\Film.mkv", mapper.ToPhysical(@"D:\Films2\Film.mkv"));
        Assert.Equal(@"E:\Other\Film.mkv", mapper.ToPhysical(@"E:\Other\Film.mkv"));
    }

    [Fact]
    public void Unconfigured_And_Invalid_Mappings_Leave_Paths_Unchanged()
    {
        var mapper = new PathMapper(new MovieListingOptions { PathMappings = ["", "no-equals", "=local", "canonical="] });

        Assert.False(mapper.HasMappings);
        Assert.Equal(@"D:\Films\Film.mp4", mapper.ToPhysical(@"D:\Films\Film.mp4"));
        Assert.Equal(@"D:\Films\Film.mp4", mapper.ToCanonical(@"D:\Films\Film.mp4"));
    }

    [Fact]
    public async Task Mapped_Host_Keeps_Local_Paths_In_App_And_Canonical_Windows_Paths_In_Catalog()
    {
        using var temp = new TempDirectory();
        var canonicalRoot = @"D:\Films";
        var localRoot = Path.Combine(temp.Path, "library");

        await using var app = await TestApp.CreateAsyncWithOmdbAsync(
            temp,
            new FakeOmdbClient(),
            pathMappings: [$"{canonicalRoot}={localRoot}"]);

        var filmFolder = TestApp.CreateMovieFolder(app.LibraryDirectory, "Ballerina (2025)", "Ballerina.2025.mp4");
        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var playlists = scope.ServiceProvider.GetRequiredService<IPlaylistService>();

            var library = await libraries.CreateLibraryAsync("Movies");
            var added = await folders.AddFolderAsync(library.Id, app.LibraryDirectory);
            Assert.Equal(Path.TrimEndingDirectorySeparator(app.LibraryDirectory), added.Path, ignoreCase: true);

            await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
            var movie = (await catalog.SearchAsync(new MovieQuery())).Items.Single();
            movieId = movie.Id;

            // This host (the container) works with its mounted paths and can open the video from them.
            Assert.Equal(Path.TrimEndingDirectorySeparator(filmFolder), movie.FolderPath, ignoreCase: true);
            Assert.Equal(Path.Combine(filmFolder, "Ballerina.2025.mp4"), movie.VideoFilePath, ignoreCase: true);
            Assert.NotNull(VideoFiles.ResolvePlayablePath(movie.FolderPath, movie.VideoFilePath));

            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var fetched = await metadata.FetchAsync(movie.Id, force: false);
            Assert.Equal(FetchOutcome.Matched, fetched.Outcome);
            Assert.True(File.Exists(Path.Combine(filmFolder, "movie.nfo")));
            Assert.True(File.Exists(Path.Combine(filmFolder, "poster.jpg")));
            var reloaded = await catalog.GetMovieAsync(movie.Id);
            Assert.Equal(Path.TrimEndingDirectorySeparator(filmFolder), reloaded!.FolderPath, ignoreCase: true);

            var playlist = await playlists.CreatePlaylistAsync("Favourites");
            Assert.True(await playlists.AddMovieAsync(playlist.Id, movie.Id));
            Assert.Equal(1, (await playlists.GetPlaylistAsync(playlist.Id))!.MovieCount);
        }

        // The Windows host sees the same rows at D:\Films because catalog.db stores canonical paths.
        var connectionString = $"Data Source={Path.Combine(app.AppDataDirectory, "catalog.db")}";
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        await connection.OpenAsync();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """SELECT "Path" FROM "LibraryFolders";""";
            Assert.Equal(canonicalRoot, (string?)await command.ExecuteScalarAsync());
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """SELECT "FolderPath", "VideoFilePath" FROM "Movies" WHERE "Id" = $id;""";
            command.Parameters.AddWithValue("$id", movieId.ToString().ToUpperInvariant());
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(@"D:\Films\Ballerina (2025)", reader.GetString(0));
            Assert.Equal(@"D:\Films\Ballerina (2025)\Ballerina.2025.mp4", reader.GetString(1));
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """SELECT "FolderPath" FROM "PlaylistItems";""";
            Assert.Equal(@"D:\Films\Ballerina (2025)", (string?)await command.ExecuteScalarAsync());
        }
    }
}
