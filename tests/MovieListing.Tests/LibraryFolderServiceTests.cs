using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class LibraryFolderServiceTests
{
    [Fact]
    public async Task Add_Validates_Duplicates_Nesting_And_Missing_Folders()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var nested = Path.Combine(app.LibraryDirectory, "Action", "Nested");
        Directory.CreateDirectory(nested);
        var sibling = Path.Combine(app.LibraryDirectory, "Thriller");
        Directory.CreateDirectory(sibling);

        using var scope = app.Services.CreateScope();
        var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();

        var added = await folders.AddFolderAsync(app.LibraryDirectory);
        Assert.Equal(Path.TrimEndingDirectorySeparator(app.LibraryDirectory), added.Path);

        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(app.LibraryDirectory));
        Assert.Contains("already", duplicate.Message);

        var inside = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(sibling));
        Assert.Contains("covered", inside.Message);

        // The reverse order is rejected too: add an inner folder first, then try to add its parent.
        await folders.RemoveFolderAsync(added.Id);
        await folders.AddFolderAsync(sibling);
        var contains = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(app.LibraryDirectory));
        Assert.Contains("contains", contains.Message);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(Path.Combine(app.LibraryDirectory, "Does Not Exist")));
        Assert.Contains("does not exist", missing.Message);
    }

    [Fact]
    public async Task Removing_A_Folder_Only_Removes_The_Index_Not_Files()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Ballerina (2025) [1080p]", "Ballerina.2025.mp4");
        var sidecar = Path.Combine(app.LibraryDirectory, "Ballerina (2025) [1080p]", ".movievault");
        Directory.CreateDirectory(sidecar);
        var sidecarFile = Path.Combine(sidecar, "movie.json");
        await File.WriteAllTextAsync(sidecarFile, "{}");

        Guid folderId;
        using (var scope = app.Services.CreateScope())
        {
            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            folderId = (await folders.AddFolderAsync(app.LibraryDirectory)).Id;
            await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
        }

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            Assert.Equal(1, (await catalog.GetStatsAsync()).TotalMovies);

            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            await folders.RemoveFolderAsync(folderId);

            Assert.Empty(await folders.GetFoldersAsync());
            Assert.Equal(0, (await catalog.GetStatsAsync()).TotalMovies);
        }

        // Files, including the app sidecar, stay exactly where they were.
        Assert.True(File.Exists(sidecarFile));
        Assert.True(File.Exists(Path.Combine(app.LibraryDirectory, "Ballerina (2025) [1080p]", "Ballerina.2025.mp4")));
        Assert.True(File.Exists(Path.Combine(app.LibraryDirectory, "Ballerina (2025) [1080p]", "www.YTS.MX.jpg")));
    }
}
