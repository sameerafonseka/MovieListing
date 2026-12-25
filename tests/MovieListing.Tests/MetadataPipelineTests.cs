using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Services;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class MetadataPipelineTests
{
    private const string BallerinaFolder = "Ballerina (2025) [1080p] [BluRay] [5.1] [YTS.MX]";
    private const string BallerinaVideo = "Ballerina.2025.1080p.BluRay.x264.AAC5.1-[YTS.MX].mp4";

    [Fact]
    public async Task Scan_Then_Fetch_Writes_Generic_Files_And_Preserves_Existing_Files()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);

        await AddFolderAsync(app);
        var scan = await ScanAsync(app);
        Assert.Equal(1, scan.Found);
        Assert.Equal(1, scan.Added);
        Assert.Equal(0, scan.Imported);

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var list = await catalog.SearchAsync(new MovieQuery());
            var movie = Assert.Single(list.Items);
            movieId = movie.Id;
            Assert.Equal("Ballerina", movie.Title);
            Assert.Equal(2025, movie.Year);
            Assert.Equal(MetadataState.NotFetched, movie.State);

            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var result = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);
            Assert.Null(result.Notice);
        }

        // Generic files at the root of the film folder.
        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
        Assert.True(File.Exists(Path.Combine(folder, "poster.jpg")));
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));

        // Site artwork, subtitles and the video itself were not touched.
        Assert.Equal("site logo", await File.ReadAllTextAsync(Path.Combine(folder, "www.YTS.MX.jpg")));
        Assert.Equal(2048, new FileInfo(Path.Combine(folder, BallerinaVideo)).Length);

        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal("Ballerina", nfo!.Title);
        Assert.Equal(2025, nfo.Year);
        Assert.Equal(124, nfo.RuntimeMinutes);
        Assert.Equal(ParentalRating.R, nfo.ParentalRating);
        Assert.Equal(6.9, nfo.ImdbRating);
        Assert.Equal(42000, nfo.ImdbVotes);
        Assert.Equal(FakeOmdbClient.BallerinaId, nfo.ImdbId);
        Assert.Equal(["Action", "Thriller"], nfo.Genres);
        Assert.Equal("Ana de Armas, Keanu Reeves, Ian McShane", nfo.Actors);

        var state = new MovieFileStore().ReadState(folder);
        Assert.Equal("OMDb", state.Source);
        Assert.Equal(FakeOmdbClient.BallerinaId, state.ImdbId);
        Assert.True(state.OwnedFileHashes.ContainsKey("movie.nfo"));
        Assert.True(state.OwnedFileHashes.ContainsKey("poster.jpg"));
        Assert.False(state.NfoKeptExternal);
        Assert.True(File.Exists(Path.Combine(folder, ".movievault", "movie.json")));

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var stats = await catalog.GetStatsAsync();
            Assert.Equal(1, stats.TotalMovies);
            Assert.Equal(1, stats.Matched);
            Assert.Equal(0, stats.Conflicts);
            Assert.Equal(6.9, stats.AverageImdb);
            Assert.Equal(1, stats.FolderCount);

            await AssertFilterCount(catalog, new MovieQuery { MinImdbRating = 6.5 }, 1);
            await AssertFilterCount(catalog, new MovieQuery { MinImdbRating = 7.0 }, 0);
            await AssertFilterCount(catalog, new MovieQuery { ParentalRatings = [ParentalRating.R] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { ParentalRatings = [ParentalRating.PG, ParentalRating.PG13] }, 0);
            await AssertFilterCount(catalog, new MovieQuery { Genres = ["Action"] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { Genres = ["Comedy"] }, 0);
            await AssertFilterCount(catalog, new MovieQuery { Languages = ["English"] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { Languages = ["Sinhala"] }, 0);
            await AssertFilterCount(catalog, new MovieQuery { Languages = ["English", "Sinhala"] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { SexNuditySeverities = [ContentSeverity.None] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { SexNuditySeverities = [ContentSeverity.Mild, ContentSeverity.Moderate] }, 0);
            await AssertFilterCount(catalog, new MovieQuery { ViolenceSeverities = [ContentSeverity.Severe] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { ViolenceSeverities = [ContentSeverity.Mild] }, 0);
            await AssertFilterCount(catalog, new MovieQuery
            {
                SexNuditySeverities = [ContentSeverity.None],
                ViolenceSeverities = [ContentSeverity.Severe]
            }, 1);
            await AssertFilterCount(catalog, new MovieQuery { YearFrom = 2025, YearTo = 2025 }, 1);
            await AssertFilterCount(catalog, new MovieQuery { MaxRuntimeMinutes = 120 }, 0);
            await AssertFilterCount(catalog, new MovieQuery { MaxRuntimeMinutes = 125 }, 1);
            await AssertFilterCount(catalog, new MovieQuery { Search = "keanu" }, 1);
            await AssertFilterCount(catalog, new MovieQuery { Search = "nobody" }, 0);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal("OMDb", movie.Source);
            Assert.Equal("R", movie.RatedRaw);
            Assert.Equal("poster.jpg", movie.PosterFileName);
            Assert.Equal(ContentSeverity.None, movie.SexNuditySeverity);
            Assert.Equal(ContentSeverity.Severe, movie.ViolenceSeverity);
        }

        // A second scan is idempotent and leaves saved metadata alone.
        var secondScan = await ScanAsync(app);
        Assert.Equal(1, secondScan.Found);
        Assert.Equal(0, secondScan.Added);
        Assert.Equal(1, secondScan.Updated);
        Assert.Equal(0, secondScan.Removed);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var list = await catalog.SearchAsync(new MovieQuery());
            Assert.Single(list.Items);
            Assert.Equal(MetadataState.Matched, list.Items[0].State);
        }
    }

    [Fact]
    public async Task Refresh_Reuses_The_Confirmed_Imdb_Id_And_Does_Not_Reopen_An_Ambiguous_Search()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;

            Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(movieId, true)).Outcome);
            var searchesAfterFirstFetch = app.Omdb.SearchCalls;
            Assert.Equal(1, searchesAfterFirstFetch);

            // If a refresh repeated the title search now, these two same-title results would be ambiguous.
            app.Omdb.SearchResults["Ballerina"] =
            [
                new OmdbSearchItem("Ballerina", 2025, FakeOmdbClient.BallerinaId, null),
                new OmdbSearchItem("Ballerina", 2024, "tt9999999", null)
            ];

            var refresh = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, refresh.Outcome);
            Assert.Equal(searchesAfterFirstFetch, app.Omdb.SearchCalls);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal(FakeOmdbClient.BallerinaId, movie.ImdbId);
            Assert.Equal("OMDb", movie.Source);
            Assert.Equal(6.9, movie.ImdbRating);
            Assert.Equal(["Action", "Thriller"], movie.MovieGenres.Select(g => g.Name).OrderBy(g => g).ToArray());
        }
    }

    [Fact]
    public async Task Match_Search_Accepts_Imdb_Ids_And_Title_Links_And_Returns_A_Poster()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

        // A bare ID; the supplied year is ignored for an exact IMDb lookup.
        var byId = await metadata.SearchAsync("tt1000001", 1999);
        var idResult = Assert.Single(byId);
        Assert.Equal(FakeOmdbClient.BallerinaId, idResult.ImdbId);
        Assert.Equal("Ballerina", idResult.Title);
        Assert.Equal(2025, idResult.Year);
        Assert.Equal("https://posters.test/ballerina.jpg", idResult.PosterUrl);
        Assert.Equal(0, app.Omdb.SearchCalls);
        Assert.Equal(1, app.Omdb.DetailCalls);

        // A full IMDb title URL with a tracking query string, including uppercase TT.
        var byUrl = await metadata.SearchAsync("https://www.imdb.com/title/tt2000002/?ref_=fn_all_ttl_1", null);
        var urlResult = Assert.Single(byUrl);
        Assert.Equal(FakeOmdbClient.ExistingFilmId, urlResult.ImdbId);
        Assert.Equal("Existing Film", urlResult.Title);
        Assert.Equal(2024, urlResult.Year);
        Assert.Equal("https://posters.test/existing.jpg", urlResult.PosterUrl);
        Assert.Equal(0, app.Omdb.SearchCalls);
        Assert.Equal(2, app.Omdb.DetailCalls);

        var upper = await metadata.SearchAsync("  TT3000003  ", 1800);
        Assert.Equal(FakeOmdbClient.PosterClashId, Assert.Single(upper).ImdbId);
        Assert.Equal(0, app.Omdb.SearchCalls);

        // Valid IMDb reference, but OMDb has no such title.
        Assert.Empty(await metadata.SearchAsync("https://www.imdb.com/title/tt9999999/", null));

        // An IMDb person link and a malformed tt ID are rejected with an explanatory message instead of a title search.
        var personLink = await Assert.ThrowsAsync<InvalidOperationException>(() => metadata.SearchAsync("https://www.imdb.com/name/nm0000206/", null));
        Assert.Contains("tt0133093", personLink.Message);
        var malformedId = await Assert.ThrowsAsync<InvalidOperationException>(() => metadata.SearchAsync("tt123", null));
        Assert.Contains("IMDb", malformedId.Message);
        Assert.Equal(0, app.Omdb.SearchCalls);
    }

    [Fact]
    public async Task Match_Search_Fills_Missing_Posters_From_Full_OMDb_Details()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        // OMDb's short search record has no poster; the full detail record does.
        app.Omdb.SearchResults["Poster Clash"] = [new OmdbSearchItem("Poster Clash", 2023, FakeOmdbClient.PosterClashId, null)];

        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var results = await metadata.SearchAsync("Poster Clash", 2023);

        var candidate = Assert.Single(results);
        Assert.Equal(FakeOmdbClient.PosterClashId, candidate.ImdbId);
        Assert.Equal("https://posters.test/clash.jpg", candidate.PosterUrl);
        Assert.Equal(1, app.Omdb.SearchCalls);
        Assert.Equal(1, app.Omdb.DetailCalls);
    }

    [Fact]
    public async Task Auto_Review_Candidates_Are_Enriched_With_Posters_From_Details()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        // Two indistinguishable search results force the review queue; only one has a detailed poster record.
        app.Omdb.SearchResults["Ballerina"] =
        [
            new OmdbSearchItem("Ballerina", 2025, FakeOmdbClient.BallerinaId, null),
            new OmdbSearchItem("Ballerina", 2025, "tt1000404", null)
        ];

        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;

        var result = await metadata.FetchAsync(movieId, force: true);
        Assert.Equal(FetchOutcome.NeedsReview, result.Outcome);

        var movie = await catalog.GetMovieAsync(movieId);
        var candidates = CandidateList.Deserialize(movie!.CandidatesJson);
        Assert.Equal(2, candidates.Count);

        var withPoster = candidates.Single(c => c.ImdbId == FakeOmdbClient.BallerinaId);
        Assert.Equal("https://posters.test/ballerina.jpg", withPoster.PosterUrl);
        Assert.Equal(2, app.Omdb.DetailCalls); // one successful detail lookup and one "not found" for the unknown ID

        // Selecting the reviewed IMDb ID applies it directly, without repeating the title search.
        var searchesBeforeApply = app.Omdb.SearchCalls;
        var applied = await metadata.FetchAsync(movieId, force: true, withPoster.ImdbId);
        Assert.Equal(FetchOutcome.Matched, applied.Outcome);
        Assert.Equal(searchesBeforeApply, app.Omdb.SearchCalls);
        Assert.Equal(FakeOmdbClient.BallerinaId, (await catalog.GetMovieAsync(movieId))!.ImdbId);
    }

    [Fact]
    public async Task Existing_Nfo_Is_Backed_Up_And_Replaced_Automatically()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var nfoBytes = Encoding.UTF8.GetBytes(SampleNfo.ExistingFilm);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, "Existing Film (2024)", "Existing.Film.2024.mp4", existingNfo: SampleNfo.ExistingFilm);

        await AddFolderAsync(app);
        await ScanAsync(app);
        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
        }

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var fetch = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, fetch.Outcome);
            Assert.NotNull(fetch.Notice);
            Assert.Contains("backed up", fetch.Notice);
        }

        // The existing NFO was backed up before being replaced with OMDb data.
        var expectedBackup = Path.Combine(folder, ".movievault", "backups");
        var backupFiles = Directory.EnumerateFiles(expectedBackup, "movie.nfo", SearchOption.AllDirectories).ToList();
        Assert.Single(backupFiles);
        Assert.Equal(nfoBytes, await File.ReadAllBytesAsync(backupFiles[0]));

        Assert.NotEqual(nfoBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "movie.nfo")));
        var newNfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.Equal("New Director", newNfo!.Director);
        Assert.Equal(7.2, newNfo.ImdbRating);
        Assert.True(File.Exists(Path.Combine(folder, "poster.jpg")));

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.False(movie.NfoKeptExternal);
            Assert.Equal("OMDb", movie.Source);
            Assert.Equal("New Director", movie.Director);
            Assert.Equal(0, (await catalog.GetStatsAsync()).Conflicts);
        }
    }

    [Fact]
    public async Task Existing_Nfo_Can_Be_Kept_With_Use_Existing()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var nfoBytes = Encoding.UTF8.GetBytes(SampleNfo.ExistingFilm);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, "Existing Film (2024)", "Existing.Film.2024.mp4", existingNfo: SampleNfo.ExistingFilm);

        await AddFolderAsync(app);
        await ScanAsync(app);
        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
        }

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var resolved = await metadata.ResolveConflictAsync(movieId, ConflictAction.UseExisting);
            Assert.Equal(FetchOutcome.Matched, resolved.Outcome);
        }

        // The pre-existing NFO is still byte-for-byte identical. Its facts won over the OMDb fixture.
        Assert.Equal(nfoBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "movie.nfo")));
        Assert.False(Directory.Exists(Path.Combine(folder, ".movievault", "backups")));

        // A missing poster was fetched using the IMDb ID from the existing NFO.
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));

        var state = new MovieFileStore().ReadState(folder);
        Assert.True(state.NfoKeptExternal);
        Assert.False(state.PosterKeptExternal);
        Assert.Equal("Existing NFO", state.Source);
        Assert.False(state.OwnedFileHashes.ContainsKey("movie.nfo"));
        Assert.True(state.OwnedFileHashes.ContainsKey("poster.jpg"));

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal("Existing NFO", movie.Source);
            Assert.Equal("Old Director", movie.Director);
            Assert.Equal(7.4, movie.ImdbRating);
            Assert.Equal(112, movie.RuntimeMinutes);
            Assert.Equal(7.4, (await catalog.GetStatsAsync()).AverageImdb);
            await AssertFilterCount(catalog, new MovieQuery { Genres = ["Mystery"] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { ParentalRatings = [ParentalRating.PG13] }, 1);
        }
    }

    [Fact]
    public async Task Existing_Poster_Is_Backed_Up_And_Replaced_Automatically()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var oldPoster = Encoding.UTF8.GetBytes("my own custom poster bytes");
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, "Poster Clash (2023)", "Poster.Clash.2023.mp4", existingPoster: oldPoster);

        await AddFolderAsync(app);
        await ScanAsync(app);
        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
        }

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var fetch = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, fetch.Outcome);
            Assert.NotNull(fetch.Notice);
            Assert.Contains("backed up", fetch.Notice);
        }

        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
        var backupFile = Assert.Single(Directory.EnumerateFiles(Path.Combine(folder, ".movievault", "backups"), "poster.jpg", SearchOption.AllDirectories));
        Assert.Equal(oldPoster, await File.ReadAllBytesAsync(backupFile));

        var state = new MovieFileStore().ReadState(folder);
        Assert.Equal("OMDb", state.Source);
        Assert.True(state.OwnedFileHashes.ContainsKey("poster.jpg"));
        Assert.True(state.OwnedFileHashes.ContainsKey("movie.nfo"));

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal("Poster Clash", movie.Title);
            Assert.Equal(7.8, movie.ImdbRating);
            Assert.Equal(0, (await catalog.GetStatsAsync()).Conflicts);
        }
    }

    [Fact]
    public async Task User_Edit_To_An_Owned_File_Is_Detected_And_Backed_Up_Before_Replacement()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(movieId, true)).Outcome);
        }

        var nfoPath = Path.Combine(folder, "movie.nfo");
        var edited = File.ReadAllText(nfoPath) + "\n<!-- hand edit -->";
        File.WriteAllText(nfoPath, edited);

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var fetch = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, fetch.Outcome);
            Assert.NotNull(fetch.Notice);
            Assert.Contains("backed up", fetch.Notice);
        }

        var backup = Assert.Single(Directory.EnumerateFiles(Path.Combine(folder, ".movievault", "backups"), "movie.nfo", SearchOption.AllDirectories));
        Assert.Equal(edited, await File.ReadAllTextAsync(backup));
        Assert.DoesNotContain("hand edit", await File.ReadAllTextAsync(nfoPath));
    }

    [Fact]
    public async Task Manual_Match_With_Existing_Nfo_Asks_For_Confirmation_Then_Backs_Up_And_Replaces()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        var existingNfoPath = Path.Combine(folder, "movie - Copy.nfo");
        var originalBytes = Encoding.UTF8.GetBytes(SampleNfo.ExistingFilm);
        await File.WriteAllBytesAsync(existingNfoPath, originalBytes);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;

            // The first attempt reports the conflict instead of writing anything.
            var conflict = await metadata.FetchAsync(
                movieId, force: true, MetadataSource.Omdb, FakeOmdbClient.BallerinaId);
            Assert.Equal(FetchOutcome.Conflict, conflict.Outcome);
            Assert.Contains("movie - Copy.nfo", conflict.Message);
            Assert.Equal(["movie - Copy.nfo"], conflict.ConflictingFiles);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(existingNfoPath));
            Assert.False(Directory.Exists(Path.Combine(folder, ".movievault", "backups")));

            // After confirmation the existing file is backed up, then the manual match is saved.
            var replaced = await metadata.FetchAsync(
                movieId, force: true, MetadataSource.Omdb, FakeOmdbClient.BallerinaId, replaceExistingFiles: true);
            Assert.Equal(FetchOutcome.Matched, replaced.Outcome);
            Assert.NotNull(replaced.Notice);
            Assert.Contains("backed up", replaced.Notice);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal(FakeOmdbClient.BallerinaId, movie.ImdbId);
            Assert.Equal("Ballerina", movie.Title);
        }

        Assert.False(File.Exists(existingNfoPath));
        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
        Assert.True(File.Exists(Path.Combine(folder, "poster.jpg")));
        var backupFile = Assert.Single(
            Directory.EnumerateFiles(Path.Combine(folder, ".movievault", "backups"), "movie - Copy.nfo", SearchOption.AllDirectories));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(backupFile));
        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.Equal("Ballerina", nfo!.Title);
    }

    [Fact]
    public async Task Metadata_Is_Restored_From_Folder_Sidecars_When_The_Index_Is_Empty()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
            Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(movieId, true)).Outcome);
        }

        // Simulate a lost catalog (or a new PC) by opening a fresh, empty app-data folder against the same film library.
        var rebuilt = await TestAppReopenAsync(temp, app.Omdb);
        await using var _ = rebuilt;
        await AddFolderAsync(rebuilt);
        var scan = await ScanAsync(rebuilt);
        Assert.Equal(1, scan.Found);
        Assert.Equal(1, scan.Added);
        Assert.Equal(1, scan.Imported);

        using (var scope = rebuilt.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movie = (await catalog.SearchAsync(new MovieQuery())).Items.Single();
            Assert.Equal(MetadataState.Matched, movie.State);
            Assert.Equal("Ballerina", movie.Title);
            Assert.Equal(6.9, movie.ImdbRating);
            Assert.Equal("poster.jpg", movie.PosterFileName);
            Assert.Equal("OMDb", movie.Source);

            // Ownership survives too: a forced refresh may update the app-owned files without a conflict prompt.
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var result = await metadata.FetchAsync(movie.Id, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);
        }
    }

    [Fact]
    public async Task Job_Service_Scans_And_Fetches_With_Progress()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);

        var job = app.Services.GetRequiredService<ILibraryJobService>();
        var events = 0;
        job.Changed += () => Interlocked.Increment(ref events);

        var started = await job.StartAsync(new LibraryJobRequest { FetchMetadata = true });
        Assert.True(started);

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (job.Current.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(40);
        }

        var snapshot = job.Current;
        Assert.False(snapshot.IsRunning);
        Assert.Equal(JobPhase.Finished, snapshot.Phase);
        Assert.NotNull(snapshot.Summary);
        Assert.Equal(1, snapshot.Summary!.Found);
        Assert.Equal(1, snapshot.Summary.Matched);
        Assert.Equal(0, snapshot.Summary.Failed);
        Assert.True(events > 0);
        Assert.True(File.Exists(Path.Combine(app.LibraryDirectory, BallerinaFolder, "movie.nfo")));

        // A second run has nothing left to fetch and does not re-download or duplicate anything.
        Assert.True(await job.StartAsync(new LibraryJobRequest { FetchMetadata = true }));
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (job.Current.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(40);
        }

        Assert.Equal(JobPhase.Finished, job.Current.Phase);
        Assert.Equal(0, job.Current.Summary!.MetadataAttempted);

        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        Assert.Equal(1, (await catalog.GetStatsAsync()).TotalMovies);
    }

    [Fact]
    public async Task Job_Service_Auto_Replaces_Existing_Nfo_And_Resolves_Legacy_Conflicts()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var nfoBytes = Encoding.UTF8.GetBytes(SampleNfo.ExistingFilm);
        var folder = TestApp.CreateMovieFolder(
            app.LibraryDirectory, "Existing Film (2024)", "Existing.Film.2024.mp4", existingNfo: SampleNfo.ExistingFilm);
        await AddFolderAsync(app);
        await ScanAsync(app);

        // Simulate a film left in the old needs-decision state by an earlier scan.
        using (var scope = app.Services.CreateScope())
        {
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<Infrastructure.Persistence.MovieListingDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            var existingMovie = await db.Movies.SingleAsync();
            existingMovie.State = MetadataState.Conflict;
            existingMovie.ErrorMessage = "Existing movie.nfo found in this folder.";
            await db.SaveChangesAsync();
        }

        var job = app.Services.GetRequiredService<ILibraryJobService>();
        Assert.True(await job.StartAsync(new LibraryJobRequest { FetchMetadata = true }));
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (job.Current.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(40);
        }

        var summary = job.Current.Summary!;
        Assert.Equal(JobPhase.Finished, job.Current.Phase);
        Assert.Equal(1, summary.Matched);
        Assert.Equal(0, summary.Conflicts);
        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
        var backupFile = Assert.Single(
            Directory.EnumerateFiles(Path.Combine(folder, ".movievault", "backups"), "movie.nfo", SearchOption.AllDirectories));
        Assert.Equal(nfoBytes, await File.ReadAllBytesAsync(backupFile));
        Assert.Equal("New Director", NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"))!.Director);

        using var verifyScope = app.Services.CreateScope();
        var catalog = verifyScope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        var movie = (await catalog.SearchAsync(new MovieQuery())).Items.Single();
        Assert.Equal(MetadataState.Matched, movie.State);
        Assert.Equal(0, (await catalog.GetStatsAsync()).Conflicts);
    }

    [Fact]
    public async Task Needs_Attention_Filter_Includes_Unmatched_Films()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Ballerina (2025)", "Ballerina.2025.mp4");
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Existing Film (2024)", "Existing.Film.2024.mp4");
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Poster Clash (2023)", "Poster.Clash.2023.mp4");
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Visal Adare (2024)", "Visal.Adare.2024.mp4");
        await AddFolderAsync(app);

        var job = app.Services.GetRequiredService<ILibraryJobService>();
        Assert.True(await job.StartAsync(new LibraryJobRequest { FetchMetadata = true }));
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (job.Current.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(40);
        }

        Assert.Equal(4, job.Current.Summary!.Matched);

        using (var scope = app.Services.CreateScope())
        {
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<Infrastructure.Persistence.MovieListingDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            var movies = await db.Movies.OrderBy(m => m.Title).ToListAsync();
            movies.Single(m => m.Title == "Existing Film").State = MetadataState.Failed;
            movies.Single(m => m.Title == "Poster Clash").State = MetadataState.NeedsReview;
            movies.Single(m => m.Title == "Visal Adare").State = MetadataState.NotFetched;
            await db.SaveChangesAsync();
        }

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var attention = await catalog.SearchAsync(new MovieQuery { NeedsAttentionOnly = true });
            Assert.Equal(3, attention.TotalCount);
            Assert.Equal(
                ["Existing Film", "Poster Clash", "Visal Adare"],
                attention.Items.Select(m => m.Title).ToArray());
            Assert.Equal(3, (await catalog.GetStatsAsync()).NeedsAttention);
            Assert.Equal(4, (await catalog.SearchAsync(new MovieQuery())).TotalCount);
        }
    }

    [Fact]
    public async Task Job_Service_Reports_When_No_Api_Key_Is_Configured()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        using (var keyScope = app.Services.CreateScope())
        {
            await keyScope.ServiceProvider.GetRequiredService<ISettingsService>().SaveOmdbApiKeyAsync(null);
        }

        var job = app.Services.GetRequiredService<ILibraryJobService>();
        Assert.True(await job.StartAsync(new LibraryJobRequest { FetchMetadata = true }));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (job.Current.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(40);
        }

        var summary = job.Current.Summary!;
        Assert.Equal(JobPhase.Finished, job.Current.Phase);
        Assert.Equal(1, summary.Found);
        Assert.True(summary.MetadataSkippedNoKey);
        Assert.Equal(0, summary.MetadataAttempted);
        Assert.Contains("OMDb API key", job.Current.Message);

        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        var movie = (await catalog.SearchAsync(new MovieQuery())).Items.Single();
        Assert.Equal(MetadataState.NotFetched, movie.State);
    }

    [Fact]
    public async Task Sinhala_film_keeps_native_title_and_displays_bilingual_title()
    {
        const string folderName = "Visal Adare  - විසල් ආදරේ (2024)";
        const string videoName = "Visal Adare  - විසල් ආදරේ (2024).mp4";
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, folderName, videoName);
        await AddFolderAsync(app);
        await ScanAsync(app);

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var scanned = (await catalog.SearchAsync(new MovieQuery())).Items.Single();
            movieId = scanned.Id;

            // The English half of the folder name is used as the searchable title.
            Assert.Equal("Visal Adare", scanned.Title);
            Assert.Equal("විසල් ආදරේ", scanned.OriginalTitle);

            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var result = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);
        }

        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal("Visal Adare", nfo!.Title);
        Assert.Equal("විසල් ආදරේ", nfo.OriginalTitle);
        Assert.Equal("Sinhala", nfo.Language);
        Assert.Equal("Sri Lanka", nfo.Country);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal("Sinhala", movie!.Language);
            Assert.Equal("විසල් ආදරේ", movie.OriginalTitle);
            Assert.Equal("Visal Adare - විසල් ආදරේ", MovieListing.Core.Utilities.MovieTitleFormatter.Format(movie));
            await AssertFilterCount(catalog, new MovieQuery { Search = "විසල්" }, 1);
            await AssertFilterCount(catalog, new MovieQuery { Languages = ["Sinhala"] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { Languages = ["Sinhala", "Hindi"] }, 1);
            await AssertFilterCount(catalog, new MovieQuery { Languages = ["English", "Hindi"] }, 0);
        }
    }

    [Fact]
    public async Task Sinhala_film_falls_back_to_films_lk_when_OMDb_poster_is_broken()
    {
        const string folderName = "Visal Adare  - විසල් ආදරේ (2024)";
        const string videoName = "Visal Adare  - විසල් ආදරේ (2024).mp4";
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        app.Omdb.Details[FakeOmdbClient.SinhalaFilmId] = app.Omdb.Details[FakeOmdbClient.SinhalaFilmId] with
        {
            PosterUrl = "https://broken.test/missing.jpg"
        };
        app.FilmsLk.PosterUrls["Visal Adare"] = "https://posters.test/visal-lk.jpg";

        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, folderName, videoName);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var result = await metadata.FetchAsync(movieId, force: true);

            Assert.Equal(FetchOutcome.Matched, result.Outcome);
            Assert.Contains("films.lk", result.Notice);
        }

        Assert.True(File.Exists(Path.Combine(folder, "poster.jpg")));
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.Contains("Visal Adare", app.FilmsLk.Queries);
    }

    [Fact]
    public async Task Normal_fetch_backfills_Parents_Guide_for_already_matched_films()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        app.ParentsGuide.Guides.Remove(FakeOmdbClient.BallerinaId);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

            Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(movieId, force: true)).Outcome);

            var before = await catalog.GetMovieAsync(movieId);
            Assert.Equal(ContentSeverity.Unknown, before!.SexNuditySeverity);
            Assert.Equal(ContentSeverity.Unknown, before.ViolenceSeverity);
            Assert.Null(before.ParentsGuideFetchedUtc);

            // The next normal pass (as run by Scan & fetch info) fills in the guide without refetching OMDb details.
            var searchesBefore = app.Omdb.SearchCalls;
            app.ParentsGuide.Guides[FakeOmdbClient.BallerinaId] =
                new ParentsGuideRatings(ContentSeverity.None, ContentSeverity.Severe);

            var backfill = await metadata.FetchAsync(movieId, force: false);
            Assert.Equal(FetchOutcome.Matched, backfill.Outcome);
            Assert.Equal(searchesBefore, app.Omdb.SearchCalls);

            var after = await catalog.GetMovieAsync(movieId);
            Assert.Equal(ContentSeverity.None, after!.SexNuditySeverity);
            Assert.Equal(ContentSeverity.Severe, after.ViolenceSeverity);
            Assert.NotNull(after.ParentsGuideFetchedUtc);

            Assert.Equal(FetchOutcome.Skipped, (await metadata.FetchAsync(movieId, force: false)).Outcome);
        }
    }

    private static async Task<TestApp> TestAppReopenAsync(TempDirectory temp, FakeOmdbClient omdb)
    {
        // Reuse the same fake OMDb instance but start with a completely empty catalog database and settings.
        return await TestApp.CreateAsyncWithOmdbAsync(temp, omdb, appDataFolderName: "appdata-rebuilt");
    }

    private static async Task AddFolderAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        var libraries = scope.ServiceProvider.GetRequiredService<ILibraryService>();
        var library = (await libraries.GetLibrariesAsync()).FirstOrDefault()
            ?? await libraries.CreateLibraryAsync("Movies");
        await scope.ServiceProvider.GetRequiredService<ILibraryFolderService>().AddFolderAsync(library.Id, app.LibraryDirectory);
    }

    private static async Task<ScanSummary> ScanAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync();
    }

    private static async Task AssertFilterCount(IMovieCatalogService catalog, MovieQuery query, int expected)
    {
        var result = await catalog.SearchAsync(query);
        Assert.Equal(expected, result.TotalCount);
    }
}
