using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class RemoveMovieTests
{
    private const string BallerinaFolder = "Ballerina (2025) [1080p] [BluRay] [5.1] [YTS.MX]";
    private const string BallerinaVideo = "Ballerina.2025.1080p.BluRay.x264.AAC5.1-[YTS.MX].mp4";

    [Fact]
    public async Task Remove_Deletes_Every_Index_Row_For_The_Film_Folder_And_Leaves_Files_On_Disk()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);

        LibrarySummary libraryA;
        LibrarySummary libraryB;
        using (var scope = app.Services.CreateScope())
        {
            var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
            libraryA = await libraries.CreateLibraryAsync("Library A");
            libraryB = await libraries.CreateLibraryAsync("Library B");
            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            await folders.AddFolderAsync(libraryA.Id, app.LibraryDirectory);
            await folders.AddFolderAsync(libraryB.Id, app.LibraryDirectory);

            var scan = await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
            Assert.Equal(2, scan.Added);

            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var fetched = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, fetched.Outcome);

            Assert.True(await catalog.RemoveMovieAsync(movieId));

            Assert.Equal(0, (await catalog.SearchAsync(new MovieQuery())).TotalCount);
            Assert.Equal(0, (await catalog.SearchAsync(new MovieQuery { LibraryId = libraryA.Id })).TotalCount);
            Assert.Equal(0, (await catalog.SearchAsync(new MovieQuery { LibraryId = libraryB.Id })).TotalCount);
            Assert.Equal(0, (await catalog.GetStatsAsync()).TotalMovies);
            Assert.Empty(await catalog.GetGenresAsync());
            Assert.Null(await catalog.GetMovieAsync(movieId));
            Assert.False(await catalog.RemoveMovieAsync(movieId));
            Assert.False(await catalog.RemoveMovieAsync(Guid.NewGuid()));

            var summaries = await libraries.GetLibrariesAsync();
            Assert.All(summaries, library => Assert.Equal(0, library.MovieCount));
        }

        // Index-only removal: the film files and metadata files stay untouched.
        Assert.True(File.Exists(Path.Combine(folder, BallerinaVideo)));
        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
        Assert.True(File.Exists(Path.Combine(folder, "poster.jpg")));
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));

        // A later scan discovers the folder again, as the confirmation text says.
        using (var scope = app.Services.CreateScope())
        {
            var scan = await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
            Assert.Equal(2, scan.Added);
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            Assert.Equal(1, (await catalog.SearchAsync(new MovieQuery())).TotalCount);
        }
    }
}
