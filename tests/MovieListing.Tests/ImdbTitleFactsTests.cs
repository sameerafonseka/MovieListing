using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Services;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class ImdbTitleFactsTests
{
    private const string BallerinaFolder = "Ballerina (2025) [1080p] [BluRay] [5.1] [YTS.MX]";
    private const string BallerinaVideo = "Ballerina.2025.1080p.BluRay.x264.AAC5.1-[YTS.MX].mp4";

    [Fact]
    public async Task OMDb_poster_404_falls_back_to_the_IMDb_poster()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        app.Omdb.Details[FakeOmdbClient.BallerinaId] = app.Omdb.Details[FakeOmdbClient.BallerinaId] with
        {
            PosterUrl = "https://broken.test/missing.jpg"
        };
        app.Imdb.Facts[FakeOmdbClient.BallerinaId] = new ImdbTitleFacts(
            "https://posters.test/imdb-ballerina.jpg", null, null);

        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

            var result = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);
            Assert.NotNull(result.Notice);
            Assert.Contains("IMDb", result.Notice);
        }

        Assert.Contains(FakeOmdbClient.BallerinaId, app.Imdb.Queries);
        Assert.True(File.Exists(Path.Combine(folder, "poster.jpg")));
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));
        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
    }

    [Fact]
    public async Task OMDb_missing_rating_and_404_poster_are_filled_from_IMDb()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        app.Omdb.Details[FakeOmdbClient.BallerinaId] = app.Omdb.Details[FakeOmdbClient.BallerinaId] with
        {
            ImdbRating = null,
            ImdbVotes = 8,
            PosterUrl = "https://broken.test/missing.jpg"
        };
        app.Imdb.Facts[FakeOmdbClient.BallerinaId] = new ImdbTitleFacts(
            "https://posters.test/imdb-ballerina.jpg", 7.3, 91);

        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

            var result = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);
            Assert.NotNull(result.Notice);
            Assert.Contains("IMDb", result.Notice);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(7.3, movie!.ImdbRating);
            Assert.Equal(91, movie.ImdbVotes);
        }

        Assert.Equal(1, app.Imdb.Queries.Count(id => id == FakeOmdbClient.BallerinaId));
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));

        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal(7.3, nfo!.ImdbRating);
        Assert.Equal(91, nfo.ImdbVotes);
    }

    [Fact]
    public async Task ImdbTitleFactsClient_Posts_GraphQL_And_Parses_Poster_Rating_And_Votes()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            {
              "data": {
                "title": {
                  "primaryImage": {
                    "url": "https://m.media-amazon.com/images/M/poster.jpg"
                  },
                  "ratingsSummary": {
                    "aggregateRating": 7.3,
                    "voteCount": 91
                  }
                }
              }
            }
            """);
        var client = new ImdbTitleFactsClient(new HttpClient(handler));

        var facts = await client.GetAsync("TT0133093");

        Assert.NotNull(facts);
        Assert.Equal("https://m.media-amazon.com/images/M/poster.jpg", facts!.PosterUrl);
        Assert.Equal(7.3, facts.Rating);
        Assert.Equal(91, facts.Votes);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.graphql.imdb.com/", request.Uri);
        Assert.Contains("tt0133093", request.Body);
        Assert.Contains("primaryImage", request.Body);
        Assert.Contains("ratingsSummary", request.Body);
        using (var document = System.Text.Json.JsonDocument.Parse(request.Body))
        {
            var query = document.RootElement.GetProperty("query").GetString();
            Assert.NotNull(query);
            Assert.Contains("title(id: \"tt0133093\")", query);
            Assert.Contains("aggregateRating", query);
            Assert.Contains("voteCount", query);
        }

        Assert.True(request.Headers.TryGetValue("x-imdb-client-name", out var clientName));
        Assert.Equal("imdb-web-next", clientName);
    }

    [Fact]
    public async Task ImdbTitleFactsClient_Skips_Invalid_Ids_And_Returns_Null_On_Errors()
    {
        var handler = new StubHandler(HttpStatusCode.Forbidden, "{\"errors\":[]}");
        var client = new ImdbTitleFactsClient(new HttpClient(handler));

        Assert.Null(await client.GetAsync("not-an-id"));
        Assert.Empty(handler.Requests);

        Assert.Null(await client.GetAsync("tt0133093"));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"title\":{}}}")]
    [InlineData("{\"data\":{\"title\":{\"primaryImage\":null,\"ratingsSummary\":{\"aggregateRating\":0,\"voteCount\":0}}}}")]
    public void ImdbTitleFactsParser_Returns_Null_When_No_Usable_Facts_Exist(string json)
    {
        Assert.Null(ImdbTitleFactsParser.Parse(json));
    }

    [Fact]
    public void ImdbTitleFactsParser_Keeps_Rating_When_Poster_Url_Is_Invalid()
    {
        var facts = ImdbTitleFactsParser.Parse("""
            {
              "data": {
                "title": {
                  "primaryImage": { "url": "not a url" },
                  "ratingsSummary": { "aggregateRating": 7.3, "voteCount": 91 }
                }
              }
            }
            """);

        Assert.NotNull(facts);
        Assert.Null(facts!.PosterUrl);
        Assert.Equal(7.3, facts.Rating);
        Assert.Equal(91, facts.Votes);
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

    private sealed class StubHandler(HttpStatusCode statusCode, string json) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string Body, Dictionary<string, string> Headers)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add((request.Method, request.RequestUri?.ToString() ?? string.Empty, body, headers));
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
