using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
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
        var library = await scope.ServiceProvider.GetRequiredService<ILibraryService>().CreateLibraryAsync("Movies");
        var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();

        var added = await folders.AddFolderAsync(library.Id, app.LibraryDirectory);
        Assert.Equal(Path.TrimEndingDirectorySeparator(app.LibraryDirectory), added.Path);

        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(library.Id, app.LibraryDirectory));
        Assert.Contains("already", duplicate.Message);

        var inside = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(library.Id, sibling));
        Assert.Contains("covered", inside.Message);

        // The reverse order is rejected too: add an inner folder first, then try to add its parent.
        await folders.RemoveFolderAsync(added.Id);
        await folders.AddFolderAsync(library.Id, sibling);
        var contains = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(library.Id, app.LibraryDirectory));
        Assert.Contains("contains", contains.Message);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(library.Id, Path.Combine(app.LibraryDirectory, "Does Not Exist")));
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

        Guid libraryId;
        Guid folderId;
        using (var scope = app.Services.CreateScope())
        {
            var library = await scope.ServiceProvider.GetRequiredService<ILibraryService>().CreateLibraryAsync("Movies");
            libraryId = library.Id;
            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            folderId = (await folders.AddFolderAsync(libraryId, app.LibraryDirectory)).Id;
            await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
        }

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            Assert.Equal(1, (await catalog.GetStatsAsync()).TotalMovies);

            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            await folders.RemoveFolderAsync(folderId);

            Assert.Empty(await folders.GetFoldersAsync(libraryId));
            Assert.Equal(0, (await catalog.GetStatsAsync()).TotalMovies);
        }

        // Files, including the app sidecar, stay exactly where they were.
        Assert.True(File.Exists(sidecarFile));
        Assert.True(File.Exists(Path.Combine(app.LibraryDirectory, "Ballerina (2025) [1080p]", "Ballerina.2025.mp4")));
        Assert.True(File.Exists(Path.Combine(app.LibraryDirectory, "Ballerina (2025) [1080p]", "www.YTS.MX.jpg")));
    }

    [Fact]
    public async Task Libraries_Are_Validated_Named_And_Renamed()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);

        using var scope = app.Services.CreateScope();
        var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();

        var movies = await libraries.CreateLibraryAsync("  Movies  ");
        Assert.Equal("Movies", movies.Name);

        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() => libraries.CreateLibraryAsync("movies"));
        Assert.Contains("already exists", duplicate.Message);

        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() => libraries.CreateLibraryAsync("  "));
        Assert.Contains("Enter a library name", empty.Message);

        var kids = await libraries.CreateLibraryAsync("Kids");
        var renamed = await libraries.RenameLibraryAsync(kids.Id, "Family");
        Assert.Equal("Family", renamed.Name);

        var renameConflict = await Assert.ThrowsAsync<InvalidOperationException>(() => libraries.RenameLibraryAsync(movies.Id, "FAMILY"));
        Assert.Contains("already exists", renameConflict.Message);

        var list = await libraries.GetLibrariesAsync();
        Assert.Equal(["Family", "Movies"], list.Select(l => l.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(0, list.Single(l => l.Id == movies.Id).FolderCount);
    }

    [Fact]
    public async Task Same_Folder_Can_Belong_To_Different_Libraries_But_Not_Twice_To_One()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);

        using var scope = app.Services.CreateScope();
        var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
        var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();

        var first = await libraries.CreateLibraryAsync("Movies");
        var second = await libraries.CreateLibraryAsync("Family");

        var added = await folders.AddFolderAsync(first.Id, app.LibraryDirectory);
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() => folders.AddFolderAsync(first.Id, app.LibraryDirectory));
        Assert.Contains("already in this library", duplicate.Message);

        var inSecond = await folders.AddFolderAsync(second.Id, app.LibraryDirectory);
        Assert.Equal(app.LibraryDirectory, inSecond.Path);

        Assert.Single(await folders.GetFoldersAsync(first.Id));
        Assert.Single(await folders.GetFoldersAsync(second.Id));
        Assert.Equal(2, (await libraries.GetLibrariesAsync()).Sum(l => l.FolderCount));

        // Removing the folder from one library leaves the other library untouched.
        await folders.RemoveFolderAsync(added.Id);
        Assert.Empty(await folders.GetFoldersAsync(first.Id));
        Assert.Single(await folders.GetFoldersAsync(second.Id));
    }

    [Fact]
    public async Task Deleting_A_Library_Removes_Only_Database_Entries_And_Keeps_Other_Libraries()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var filmFolder = TestApp.CreateMovieFolder(app.LibraryDirectory, "Ballerina (2025)", "Ballerina.2025.mp4");

        using var scope = app.Services.CreateScope();
        var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
        var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var doomed = await libraries.CreateLibraryAsync("Doomed");
        var kept = await libraries.CreateLibraryAsync("Kept");
        await folders.AddFolderAsync(doomed.Id, app.LibraryDirectory);
        await folders.AddFolderAsync(kept.Id, app.LibraryDirectory);

        await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
        Assert.Equal(1, (await catalog.GetStatsAsync()).TotalMovies);
        Assert.Equal(1, (await catalog.GetStatsAsync(doomed.Id)).TotalMovies);
        Assert.Equal(1, (await catalog.GetStatsAsync(kept.Id)).TotalMovies);
        Assert.Single((await catalog.SearchAsync(new MovieQuery())).Items);

        // All films uses the duplicate row with the fetched metadata.
        var keptMovie = (await catalog.SearchAsync(new MovieQuery { LibraryId = kept.Id })).Items.Single();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(keptMovie.Id, force: false)).Outcome);
        var unique = Assert.Single((await catalog.SearchAsync(new MovieQuery())).Items);
        Assert.Equal(keptMovie.Id, unique.Id);
        Assert.Contains("Action", await catalog.GetGenresAsync());

        await libraries.DeleteLibraryAsync(doomed.Id);

        Assert.Null(await libraries.GetLibraryAsync(doomed.Id));
        Assert.Empty(await folders.GetFoldersAsync(doomed.Id));
        Assert.Equal(1, (await catalog.GetStatsAsync()).TotalMovies);
        Assert.Equal(0, (await catalog.GetStatsAsync(doomed.Id)).TotalMovies);
        Assert.Equal(1, (await catalog.GetStatsAsync(kept.Id)).TotalMovies);
        Assert.True(File.Exists(Path.Combine(filmFolder, "Ballerina.2025.mp4")));
    }

    [Fact]
    public async Task Scanning_And_Querying_Can_Be_Scoped_To_One_Library()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);

        var firstDir = Path.Combine(temp.Path, "first-library");
        var secondDir = Path.Combine(temp.Path, "second-library");
        Directory.CreateDirectory(firstDir);
        Directory.CreateDirectory(secondDir);
        TestApp.CreateMovieFolder(firstDir, "Ballerina (2025)", "Ballerina.2025.mp4");
        TestApp.CreateMovieFolder(secondDir, "Existing Film (2024)", "Existing.Film.2024.mp4");

        using var scope = app.Services.CreateScope();
        var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
        var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        var first = await libraries.CreateLibraryAsync("First");
        var second = await libraries.CreateLibraryAsync("Second");
        await folders.AddFolderAsync(first.Id, firstDir);
        await folders.AddFolderAsync(second.Id, secondDir);

        await scanner.ScanAsync(first.Id);

        var firstStats = await catalog.GetStatsAsync(first.Id);
        var secondStats = await catalog.GetStatsAsync(second.Id);
        Assert.Equal(1, firstStats.TotalMovies);
        Assert.Equal(0, secondStats.TotalMovies);
        Assert.Equal(1, firstStats.FolderCount);
        Assert.Equal(1, secondStats.FolderCount);
        Assert.Single((await catalog.SearchAsync(new MovieQuery { LibraryId = first.Id })).Items);
        Assert.Empty((await catalog.SearchAsync(new MovieQuery { LibraryId = second.Id })).Items);
        Assert.Single((await catalog.SearchAsync(new MovieQuery())).Items);

        await scanner.ScanAsync(second.Id);

        Assert.Equal(2, (await catalog.GetStatsAsync()).TotalMovies);
        Assert.Equal(1, (await catalog.GetStatsAsync(first.Id)).TotalMovies);
        Assert.Equal(1, (await catalog.GetStatsAsync(second.Id)).TotalMovies);
        Assert.Single((await catalog.SearchAsync(new MovieQuery { LibraryId = second.Id })).Items);

        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var firstMovie = (await catalog.SearchAsync(new MovieQuery { LibraryId = first.Id })).Items.Single();
        var fetched = await metadata.FetchAsync(firstMovie.Id, force: false);
        Assert.Equal(FetchOutcome.Matched, fetched.Outcome);
        Assert.NotEmpty(await catalog.GetGenresAsync(first.Id));
        Assert.Empty(await catalog.GetGenresAsync(second.Id));
    }

    [Fact]
    public async Task Job_Can_Scan_And_Fetch_Only_One_Library()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);

        var firstDir = Path.Combine(temp.Path, "job-first");
        var secondDir = Path.Combine(temp.Path, "job-second");
        Directory.CreateDirectory(firstDir);
        Directory.CreateDirectory(secondDir);
        TestApp.CreateMovieFolder(firstDir, "Ballerina (2025)", "Ballerina.2025.mp4");
        TestApp.CreateMovieFolder(secondDir, "Existing Film (2024)", "Existing.Film.2024.mp4");

        Guid firstId;
        Guid secondId;
        using (var scope = app.Services.CreateScope())
        {
            var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
            var folders = scope.ServiceProvider.GetRequiredService<ILibraryFolderService>();
            var first = await libraries.CreateLibraryAsync("First");
            var second = await libraries.CreateLibraryAsync("Second");
            firstId = first.Id;
            secondId = second.Id;
            await folders.AddFolderAsync(first.Id, firstDir);
            await folders.AddFolderAsync(second.Id, secondDir);
        }

        var job = app.Services.GetRequiredService<ILibraryJobService>();
        Assert.True(await job.StartAsync(new LibraryJobRequest { LibraryId = firstId, FetchMetadata = true }));
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (job.Current.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(40);
        }

        Assert.False(job.Current.IsRunning);
        Assert.Equal(JobPhase.Finished, job.Current.Phase);
        Assert.Equal(1, job.Current.Summary!.Found);
        Assert.Equal(1, job.Current.Summary.Matched);
        Assert.True(File.Exists(Path.Combine(firstDir, "Ballerina (2025)", "movie.nfo")));
        Assert.False(File.Exists(Path.Combine(secondDir, "Existing Film (2024)", "movie.nfo")));

        using var verifyScope = app.Services.CreateScope();
        var catalog = verifyScope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        Assert.Equal(1, (await catalog.GetStatsAsync()).TotalMovies);
        Assert.Equal(1, (await catalog.GetStatsAsync(firstId)).TotalMovies);
        Assert.Equal(0, (await catalog.GetStatsAsync(secondId)).TotalMovies);
        Assert.Single((await catalog.SearchAsync(new MovieQuery { LibraryId = firstId })).Items);
        Assert.Empty((await catalog.SearchAsync(new MovieQuery { LibraryId = secondId })).Items);
    }

    [Fact]
    public async Task Existing_Catalog_Is_Migrated_Into_A_Default_Movies_Library()
    {
        using var temp = new TempDirectory();
        var appData = Path.Combine(temp.Path, "appdata");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(temp.Path);

        var folderId = Guid.NewGuid();
        var legacyPath = Path.Combine(temp.Path, "library");
        Directory.CreateDirectory(legacyPath);

        var connectionString = $"Data Source={Path.Combine(appData, "catalog.db")}";
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE "LibraryFolders" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_LibraryFolders" PRIMARY KEY,
                    "Path" TEXT NOT NULL,
                    "AddedUtc" TEXT NOT NULL,
                    "LastScanUtc" TEXT NULL
                );
                CREATE TABLE "Movies" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_Movies" PRIMARY KEY,
                    "LibraryFolderId" TEXT NOT NULL,
                    "FolderPath" TEXT NOT NULL
                );
                CREATE UNIQUE INDEX "IX_LibraryFolders_Path" ON "LibraryFolders" ("Path");
                CREATE UNIQUE INDEX "IX_Movies_FolderPath" ON "Movies" ("FolderPath");
                """;
            await command.ExecuteNonQueryAsync();

            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO "LibraryFolders" ("Id", "Path", "AddedUtc")
                VALUES ($id, $path, $added);
                """;
            insert.Parameters.AddWithValue("$id", folderId.ToString());
            insert.Parameters.AddWithValue("$path", legacyPath);
            insert.Parameters.AddWithValue("$added", DateTime.UtcNow.ToString("O"));
            await insert.ExecuteNonQueryAsync();
        }

        await using var app = await TestApp.CreateAsync(temp);

        using var scope = app.Services.CreateScope();
        var libraries = await scope.ServiceProvider.GetRequiredService<ILibraryService>().GetLibrariesAsync();
        var library = Assert.Single(libraries);
        Assert.Equal("Movies", library.Name);
        Assert.Equal(1, library.FolderCount);

        var folders = await scope.ServiceProvider.GetRequiredService<ILibraryFolderService>().GetFoldersAsync(library.Id);
        var folder = Assert.Single(folders);
        Assert.Equal(folderId, folder.Id);
        Assert.Equal(legacyPath, folder.Path);
    }
}
