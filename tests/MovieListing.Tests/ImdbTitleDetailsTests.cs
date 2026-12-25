using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Services;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class ImdbTitleDetailsTests
{
    private const string GigaloId = "tt30973438";

    [Fact]
    public async Task ImdbTitleClient_Posts_GraphQL_And_Parses_Available_Title_Details()
    {
        const string json = """
            {
              "data": {
                "title": {
                  "id": "tt30973438",
                  "titleText": { "text": "Gigalo" },
                  "originalTitleText": { "text": "Gigalo" },
                  "releaseYear": null,
                  "runtime": null,
                  "genres": { "genres": [ { "text": "Drama" } ] },
                  "ratingsSummary": { "aggregateRating": null, "voteCount": 0 },
                  "primaryImage": { "url": "https://m.media-amazon.com/images/M/gigalo.jpg" },
                  "countriesOfOrigin": { "countries": [ { "text": "Sri Lanka" } ] },
                  "spokenLanguages": { "spokenLanguages": [ { "text": "Sinhala" } ] },
                  "principalCredits": [
                    {
                      "category": { "text": "Director" },
                      "credits": [ { "name": { "nameText": { "text": "Udara Palliyaguruge" } } } ]
                    },
                    {
                      "category": { "text": "Writer" },
                      "credits": [ { "name": { "nameText": { "text": "Udara Palliyaguruge" } } } ]
                    },
                    {
                      "category": { "text": "Stars" },
                      "credits": [
                        { "name": { "nameText": { "text": "Iresha Asanki De Silva" } } },
                        { "name": { "nameText": { "text": "Nita Fernando" } } }
                      ]
                    }
                  ]
                }
              }
            }
            """;
        var handler = new RecordingHandler(HttpStatusCode.OK, json);
        var client = new ImdbTitleClient(new HttpClient(handler));

        var title = await client.GetTitleAsync("TT30973438");

        Assert.NotNull(title);
        Assert.Equal(GigaloId, title!.ImdbId);
        Assert.Equal("Gigalo", title.Title);
        Assert.Null(title.OriginalTitle);
        Assert.Null(title.Year);
        Assert.Null(title.RuntimeMinutes);
        Assert.Null(title.Rating);
        Assert.Null(title.Votes);
        Assert.Equal("https://m.media-amazon.com/images/M/gigalo.jpg", title.PosterUrl);
        Assert.Equal(["Drama"], title.Genres);
        Assert.Equal("Udara Palliyaguruge", title.Director);
        Assert.Equal("Udara Palliyaguruge", title.Writers);
        Assert.Equal("Iresha Asanki De Silva, Nita Fernando", title.Actors);
        Assert.Equal("Sri Lanka", title.Country);
        Assert.Equal("Sinhala", title.Language);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.graphql.imdb.com/", request.Uri);
        using (var document = System.Text.Json.JsonDocument.Parse(request.Body))
        {
            var query = document.RootElement.GetProperty("query").GetString();
            Assert.NotNull(query);
            Assert.Contains("title(id: \"tt30973438\")", query);
            Assert.Contains("titleText", query);
            Assert.Contains("principalCredits", query);
        }

        Assert.True(request.Headers.TryGetValue("x-imdb-client-name", out var clientName));
        Assert.Equal("imdb-web-next", clientName);
    }

    [Fact]
    public void ImdbTitleParser_Reads_Year_Runtime_Rating_Credits_And_Countries()
    {
        const string json = """
            {
              "data": {
                "title": {
                  "id": "tt0133093",
                  "titleText": { "text": "The Matrix" },
                  "originalTitleText": { "text": "The Matrix" },
                  "releaseYear": { "year": 1999 },
                  "runtime": { "seconds": 8160 },
                  "genres": { "genres": [ { "text": "Action" }, { "text": "Sci-Fi" }, { "text": "action" } ] },
                  "ratingsSummary": { "aggregateRating": 8.7, "voteCount": 2100000 },
                  "primaryImage": { "url": "https://m.media-amazon.com/images/M/matrix.jpg" },
                  "countriesOfOrigin": { "countries": [ { "text": "United States" }, { "text": "Australia" } ] },
                  "spokenLanguages": { "spokenLanguages": [ { "text": "English" } ] },
                  "principalCredits": [
                    {
                      "category": { "text": "Directors" },
                      "credits": [
                        { "name": { "nameText": { "text": "Lana Wachowski" } } },
                        { "name": { "nameText": { "text": "Lilly Wachowski" } } }
                      ]
                    },
                    {
                      "category": { "text": "Writers" },
                      "credits": [
                        { "name": { "nameText": { "text": "Lilly Wachowski" } } },
                        { "name": { "nameText": { "text": "Lana Wachowski" } } }
                      ]
                    },
                    {
                      "category": { "text": "Stars" },
                      "credits": [
                        { "name": { "nameText": { "text": "Keanu Reeves" } } },
                        { "name": { "nameText": { "text": "Laurence Fishburne" } } }
                      ]
                    }
                  ]
                }
              }
            }
            """;

        var title = ImdbTitleParser.Parse(json);

        Assert.NotNull(title);
        Assert.Equal("tt0133093", title!.ImdbId);
        Assert.Equal("The Matrix", title.Title);
        Assert.Null(title.OriginalTitle);
        Assert.Equal(1999, title.Year);
        Assert.Equal(136, title.RuntimeMinutes);
        Assert.Equal(8.7, title.Rating);
        Assert.Equal(2100000, title.Votes);
        Assert.Equal("https://m.media-amazon.com/images/M/matrix.jpg", title.PosterUrl);
        Assert.Equal(["Action", "Sci-Fi"], title.Genres);
        Assert.Equal("Lana Wachowski, Lilly Wachowski", title.Director);
        Assert.Equal("Lilly Wachowski, Lana Wachowski", title.Writers);
        Assert.Equal("Keanu Reeves, Laurence Fishburne", title.Actors);
        Assert.Equal("United States, Australia", title.Country);
        Assert.Equal("English", title.Language);
    }

    [Fact]
    public void ImdbTitleParser_Keeps_A_Different_Original_Title_And_Handles_Missing_Fields()
    {
        const string json = """
            {
              "data": {
                "title": {
                  "id": "tt1234567",
                  "titleText": { "text": "English Title" },
                  "originalTitleText": { "text": "සිංහල මාතෘකාව" }
                }
              }
            }
            """;

        var title = ImdbTitleParser.Parse(json);

        Assert.NotNull(title);
        Assert.Equal("English Title", title!.Title);
        Assert.Equal("සිංහල මාතෘකාව", title.OriginalTitle);
        Assert.Null(title.Year);
        Assert.Null(title.RuntimeMinutes);
        Assert.Null(title.PosterUrl);
        Assert.Null(title.Rating);
        Assert.Null(title.Votes);
        Assert.Empty(title.Genres);
        Assert.Null(title.Director);
        Assert.Null(title.Writers);
        Assert.Null(title.Actors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"title\":{}}}")]
    [InlineData("{\"data\":{\"title\":{\"id\":\"tt0133093\"}}}")]
    [InlineData("{\"data\":{\"title\":{\"id\":\"not-an-id\",\"titleText\":{\"text\":\"X\"}}}}")]
    public void ImdbTitleParser_Returns_Null_When_Title_Or_Id_Is_Missing_Or_Invalid(string json)
    {
        Assert.Null(ImdbTitleParser.Parse(json));
    }

    [Fact]
    public async Task ImdbTitleClient_Skips_Invalid_Ids_And_Returns_Null_On_Errors()
    {
        var handler = new RecordingHandler(HttpStatusCode.Forbidden, "{\"errors\":[]}");
        var client = new ImdbTitleClient(new HttpClient(handler));

        Assert.Null(await client.GetTitleAsync("not-an-id"));
        Assert.Empty(handler.Requests);

        Assert.Null(await client.GetTitleAsync("tt0133093"));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Omdb_NotFound_Falls_Back_To_Imdb_For_Direct_Imdb_Links_And_Refresh_Uses_Imdb()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, "Gigalo (2026)", "Gigalo.2026.1080p.mp4");
        await AddFolderAsync(app);
        await ScanAsync(app);

        app.ImdbTitles.Titles[GigaloId] = new ImdbTitle
        {
            ImdbId = GigaloId,
            Title = "Gigalo",
            Genres = ["Drama"],
            Director = "Udara Palliyaguruge",
            Writers = "Udara Palliyaguruge",
            Actors = "Iresha Asanki De Silva, Nita Fernando",
            Language = "Sinhala",
            Country = "Sri Lanka",
            PosterUrl = "https://posters.test/gigalo.jpg"
        };

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var scanned = Assert.Single((await scope.ServiceProvider.GetRequiredService<IMovieCatalogService>()
                .SearchAsync(new MovieQuery())).Items);
            Assert.Equal("Gigalo", scanned.Title);
            Assert.Equal(2026, scanned.Year);
            movieId = scanned.Id;
        }

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

            // OMDb has no record for tt30973438, so the direct IMDb link resolves through IMDb.
            var candidates = await metadata.SearchAsync(
                "https://www.imdb.com/title/tt30973438/", 2026, MetadataSource.Omdb);
            var candidate = Assert.Single(candidates);
            Assert.Equal(MetadataSource.Imdb, candidate.Source);
            Assert.Equal(GigaloId, candidate.Key);
            Assert.Equal("Gigalo", candidate.Title);
            Assert.Null(candidate.Year);
            Assert.Equal("https://posters.test/gigalo.jpg", candidate.PosterUrl);
            Assert.Equal(GigaloId, candidate.ImdbId);
            Assert.Equal($"https://www.imdb.com/title/{GigaloId}/", MetadataSources.GetCandidateUrl(candidate));
            Assert.Equal(GigaloId, MetadataSources.GetCandidateReference(candidate));
            Assert.Equal(1, app.Omdb.DetailCalls);
            Assert.Equal([GigaloId], app.ImdbTitles.Queries);

            var applied = await metadata.FetchAsync(movieId, force: true, candidate.Source, candidate.Key);
            Assert.Equal(FetchOutcome.Matched, applied.Outcome);
            Assert.Contains("IMDb", applied.Message);
            Assert.Null(applied.Notice);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.NotNull(movie);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal("IMDb", movie.Source);
            Assert.Equal(GigaloId, movie.SourceId);
            Assert.Equal(GigaloId, movie.ImdbId);
            Assert.Equal("Gigalo", movie.Title);
            Assert.Equal(2026, movie.Year);
            Assert.Null(movie.RuntimeMinutes);
            Assert.Null(movie.Plot);
            Assert.Null(movie.ImdbRating);
            Assert.Null(movie.ImdbVotes);
            Assert.Equal("Udara Palliyaguruge", movie.Director);
            Assert.Equal("Udara Palliyaguruge", movie.Writers);
            Assert.Equal("Iresha Asanki De Silva, Nita Fernando", movie.Actors);
            Assert.Equal("Sinhala", movie.Language);
            Assert.Equal("Sri Lanka", movie.Country);
            Assert.Equal(["Drama"], movie.MovieGenres.Select(g => g.Name).ToArray());
            Assert.Equal("poster.jpg", movie.PosterFileName);
            Assert.Equal(2, app.ImdbTitles.Queries.Count);
            Assert.Equal(1, app.Omdb.DetailCalls);
        }

        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));

        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal("Gigalo", nfo!.Title);
        Assert.Equal(2026, nfo.Year);
        Assert.Null(nfo.RuntimeMinutes);
        Assert.Null(nfo.Plot);
        Assert.Equal(["Drama"], nfo.Genres.ToArray());
        Assert.Equal("Udara Palliyaguruge", nfo.Director);
        Assert.Equal("Udara Palliyaguruge", nfo.Writers);
        Assert.Equal("Iresha Asanki De Silva, Nita Fernando", nfo.Actors);
        Assert.Equal("Sinhala", nfo.Language);
        Assert.Equal("Sri Lanka", nfo.Country);
        Assert.Equal(GigaloId, nfo.ImdbId);
        Assert.Null(nfo.ImdbRating);
        Assert.Null(nfo.ImdbVotes);

        var state = new MovieFileStore().ReadState(folder);
        Assert.Equal("IMDb", state.Source);
        Assert.Equal(GigaloId, state.SourceId);
        Assert.Equal(GigaloId, state.ImdbId);
        Assert.True(state.IsManualMatch);

        // Refreshing keeps using IMDb instead of retrying OMDb.
        app.ImdbTitles.Titles[GigaloId] = app.ImdbTitles.Titles[GigaloId] with
        {
            RuntimeMinutes = 112,
            Rating = 8.1,
            Votes = 240
        };
        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var refreshed = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, refreshed.Outcome);
            Assert.Equal(3, app.ImdbTitles.Queries.Count);
            Assert.Equal(1, app.Omdb.DetailCalls);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(112, movie!.RuntimeMinutes);
            Assert.Equal(8.1, movie.ImdbRating);
            Assert.Equal(240, movie.ImdbVotes);
            Assert.Equal("IMDb", movie.Source);
            Assert.Equal(GigaloId, movie.SourceId);
        }
    }

    [Fact]
    public async Task Direct_Imdb_Link_Returns_Empty_When_Neither_Omdb_Nor_Imdb_Has_The_Title()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

        var results = await metadata.SearchAsync(
            "https://www.imdb.com/title/tt9999999/", null, MetadataSource.Omdb);

        Assert.Empty(results);
        Assert.Equal(["tt9999999"], app.ImdbTitles.Queries);
        Assert.Equal(1, app.Omdb.DetailCalls);
    }

    [Fact]
    public async Task Applying_Imdb_Match_Fails_Clearly_When_Imdb_Returns_No_Title()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Gigalo (2026)", "Gigalo.2026.mp4");
        await AddFolderAsync(app);
        await ScanAsync(app);

        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

        var result = await metadata.FetchAsync(movieId, force: true, MetadataSource.Imdb, GigaloId);

        Assert.Equal(FetchOutcome.Failed, result.Outcome);
        Assert.Contains("IMDb", result.Message);
        Assert.Equal(MetadataState.Failed, (await catalog.GetMovieAsync(movieId))!.State);
    }

    [Fact]
    public void MetadataSources_Recognises_Imdb_As_A_Stored_Source()
    {
        Assert.Equal(MetadataSource.Imdb, MetadataSources.FromStoredName("IMDb"));
        Assert.Equal("IMDb", MetadataSources.Name(MetadataSource.Imdb));
        Assert.Equal($"https://www.imdb.com/title/{GigaloId}/",
            MetadataSources.GetSourceUrl(MetadataSource.Imdb, GigaloId));

        var candidate = new MovieCandidate(GigaloId, "Gigalo", null, null, MetadataSource.Imdb, GigaloId);
        Assert.Equal(GigaloId, MetadataSources.GetCandidateReference(candidate));
        Assert.Equal($"https://www.imdb.com/title/{GigaloId}/", MetadataSources.GetCandidateUrl(candidate));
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

    private sealed class RecordingHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string Body, Dictionary<string, string> Headers)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var text = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add((request.Method, request.RequestUri?.ToString() ?? string.Empty, text, headers));
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}
