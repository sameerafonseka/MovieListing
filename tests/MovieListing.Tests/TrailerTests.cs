using System.Net;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Services;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class TrailerTests
{
    private const string BallerinaFolder = "Ballerina (2025) [1080p] [BluRay] [5.1] [YTS.MX]";
    private const string BallerinaVideo = "Ballerina.2025.1080p.BluRay.x264.AAC5.1-[YTS.MX].mp4";
    private const string TrailerUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
    private const string OtherTrailerUrl = "https://www.youtube.com/watch?v=9bZkp7q19f0";

    [Fact]
    public void Trailer_Reference_Parses_YouTube_Links_And_Builds_Urls()
    {
        Assert.True(TrailerReference.TryGetYouTubeKey("https://www.youtube.com/watch?v=dQw4w9WgXcQ", out var key));
        Assert.Equal("dQw4w9WgXcQ", key);
        Assert.True(TrailerReference.TryGetYouTubeKey("https://youtu.be/dQw4w9WgXcQ?t=12", out key));
        Assert.Equal("dQw4w9WgXcQ", key);
        Assert.True(TrailerReference.TryGetYouTubeKey("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ?autoplay=1", out key));
        Assert.Equal("dQw4w9WgXcQ", key);
        Assert.True(TrailerReference.TryGetYouTubeKey("dQw4w9WgXcQ", out key));
        Assert.Equal("dQw4w9WgXcQ", key);
        Assert.False(TrailerReference.TryGetYouTubeKey("https://example.com/watch?v=dQw4w9WgXcQ", out _));
        Assert.False(TrailerReference.TryGetYouTubeKey("not-a-key", out _));
        Assert.False(TrailerReference.TryGetYouTubeKey(null, out _));
        Assert.Equal(
            "https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ?autoplay=1&rel=0&modestbranding=1&iv_load_policy=3&playsinline=1",
            TrailerReference.GetEmbedUrl("dQw4w9WgXcQ"));
        Assert.Equal(
            "https://www.youtube.com/results?search_query=Ballerina%202025%20trailer",
            TrailerReference.GetYouTubeSearchUrl("Ballerina", 2025));
    }

    [Fact]
    public async Task Tmdb_Client_Finds_Id_By_Imdb_Id_And_Picks_Official_Trailer()
    {
        var handler = new RouteHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("/find/tt1000001", StringComparison.OrdinalIgnoreCase))
            {
                return """{ "movie_results": [ { "id": 550, "title": "Ballerina" } ], "tv_results": [] }""";
            }

            if (uri.Contains("/movie/550/videos", StringComparison.OrdinalIgnoreCase))
            {
                return """
                    {
                      "id": 550,
                      "results": [
                        { "key": "aaaaaaaaaaa", "site": "Vimeo", "type": "Trailer", "official": true, "iso_639_1": "en" },
                        { "key": "bbbbbbbbbbb", "site": "YouTube", "type": "Teaser", "official": true, "iso_639_1": "en" },
                        { "key": "ccccccccccc", "site": "YouTube", "type": "Trailer", "official": false, "iso_639_1": "en" },
                        { "key": "dQw4w9WgXcQ", "site": "YouTube", "type": "Trailer", "official": true, "iso_639_1": "en" },
                        { "key": "short", "site": "YouTube", "type": "Trailer", "official": true, "iso_639_1": "en" }
                      ]
                    }
                    """;
            }

            if (uri.Contains("/movie/550", StringComparison.OrdinalIgnoreCase))
            {
                return """
                    {
                      "id": 550,
                      "title": "Ballerina",
                      "tagline": "Kill or be killed.",
                      "videos": {
                        "results": [
                          { "key": "bbbbbbbbbbb", "site": "YouTube", "type": "Teaser", "official": true, "iso_639_1": "en" },
                          { "key": "dQw4w9WgXcQ", "site": "YouTube", "type": "Trailer", "official": true, "iso_639_1": "en" }
                        ]
                      }
                    }
                    """;
            }

            return "{}";
        });
        var client = new TmdbClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.themoviedb.org/3/") });

        var tmdbId = await client.FindMovieIdByImdbIdAsync("v3-key", FakeOmdbClient.BallerinaId);
        Assert.Equal("550", tmdbId);
        Assert.Null(await client.FindMovieIdByImdbIdAsync("v3-key", "not-an-imdb-id"));

        Assert.Equal(TrailerUrl, await client.GetTrailerUrlAsync("v3-key", "550"));

        var detail = await client.GetByTmdbIdAsync("v3-key", "550");
        Assert.Equal("Kill or be killed.", detail.Tagline);
        Assert.Equal(TrailerUrl, detail.TrailerUrl);
    }

    [Fact]
    public async Task Omdb_Match_And_Refresh_Merge_Tmdb_Credits_And_Trailer()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SaveTmdbCredentialAsync("tmdb-key");
        }

        app.Tmdb.TmdbIdsByImdbId[FakeOmdbClient.BallerinaId] = "550";
        app.Tmdb.Details["550"] = new TmdbMovie
        {
            TmdbId = "550",
            ImdbId = FakeOmdbClient.BallerinaId,
            Title = "Ballerina",
            Tagline = "Kill or be killed.",
            Released = new DateOnly(2025, 6, 6),
            RuntimeMinutes = 125,
            Plot = "TMDB plot that must not replace OMDb's.",
            Genres = ["Action"],
            Language = "French",
            Country = "France",
            ParentalRating = ParentalRating.PG,
            TrailerUrl = TrailerUrl,
            Credits =
            [
                new PersonCredit("Len Wiseman", CreditRole.Director),
                new PersonCredit("Ana de Armas", CreditRole.Actor, Character: "Eve", Order: 0),
                new PersonCredit("TMDB Only Actor", CreditRole.Actor, Character: "Sidekick", Order: 1),
                new PersonCredit("Producer P", CreditRole.Producer),
                new PersonCredit("Composer C", CreditRole.Composer)
            ]
        };

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = Assert.Single((await catalog.SearchAsync(new MovieQuery())).Items).Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

            var result = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.NotNull(movie);
            Assert.Equal("OMDb", movie!.Source);
            Assert.Equal(FakeOmdbClient.BallerinaId, movie.ImdbId);
            Assert.Equal("550", movie.TmdbId);
            Assert.Equal(TrailerUrl, movie.TrailerUrl);
            Assert.Equal("Kill or be killed.", movie.Tagline);

            // OMDb stays authoritative for its own fields; only blanks come from TMDB.
            Assert.Equal("A ballerina hunts the people who killed her family.", movie.Plot);
            Assert.Equal(124, movie.RuntimeMinutes);
            Assert.Equal("English", movie.Language);
            Assert.Equal("United States", movie.Country);
            Assert.Equal(ParentalRating.R, movie.ParentalRating);
            Assert.Equal(["Action", "Thriller"], movie.MovieGenres.Select(g => g.Name).OrderBy(g => g).ToArray());

            var credits = await catalog.GetMovieCreditsAsync(movieId);
            Assert.Contains(credits, c => c.Role == CreditRole.Director && c.Person!.Name == "Len Wiseman");
            Assert.Contains(credits, c => c.Role == CreditRole.Producer && c.Person!.Name == "Producer P");
            Assert.Contains(credits, c => c.Role == CreditRole.Composer && c.Person!.Name == "Composer C");
            var ana = credits.Single(c => c.Role == CreditRole.Actor && c.Person!.Name == "Ana de Armas");
            Assert.Equal("Eve", ana.Character);
            Assert.Equal(0, ana.Order);

            // OMDb-only names are kept and sort after TMDB's billed cast.
            var actors = credits.Where(c => c.Role == CreditRole.Actor).ToList();
            var keanu = actors.Single(c => c.Person!.Name == "Keanu Reeves");
            Assert.Null(keanu.Order);
            var orderedActors = actors.OrderBy(c => c.Order ?? int.MaxValue).Select(c => c.Person!.Name).ToList();
            Assert.Equal(["Ana de Armas", "TMDB Only Actor"], orderedActors.Take(2).ToArray());
            Assert.Contains("Keanu Reeves", orderedActors);
            Assert.Contains("Ian McShane", orderedActors);
        }

        var xml = XDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "movie.nfo")));
        Assert.Equal(TrailerUrl, xml.Root!.Element("trailer")?.Value);
        var tmdbUnique = xml.Root.Elements("uniqueid").Single(e => (string?)e.Attribute("type") == "tmdb");
        Assert.Equal("550", tmdbUnique.Value);
        Assert.Contains(xml.Root.Elements("actor"), a =>
            a.Element("name")?.Value == "Ana de Armas" && a.Element("role")?.Value == "Eve");
        Assert.Contains(xml.Root.Elements("actor"), a => a.Element("name")?.Value == "Keanu Reeves");

        var parsed = NfoDocument.Parse(xml);
        Assert.NotNull(parsed);
        Assert.Equal(TrailerUrl, parsed!.TrailerUrl);
        Assert.Equal("550", parsed.TmdbId);

        // Refresh runs the same OMDb path and re-applies fresh TMDB data.
        app.Tmdb.Details["550"] = app.Tmdb.Details["550"] with
        {
            TrailerUrl = OtherTrailerUrl,
            Tagline = "Updated tagline.",
            Credits =
            [
                new PersonCredit("Len Wiseman", CreditRole.Director),
                new PersonCredit("Ana de Armas", CreditRole.Actor, Character: "Eve", Order: 0)
            ]
        };
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var refresh = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, refresh.Outcome);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(OtherTrailerUrl, movie!.TrailerUrl);
            Assert.Equal("Updated tagline.", movie.Tagline);
            Assert.Equal("OMDb", movie.Source);
            Assert.Equal(2, app.Tmdb.FindCalls);
            Assert.Equal(2, app.Tmdb.DetailCalls);
            var credits = await catalog.GetMovieCreditsAsync(movieId);
            // OMDb's actors are still merged in on refresh.
            Assert.Contains(credits, c => c.Role == CreditRole.Actor && c.Person!.Name == "Keanu Reeves");
        }
    }

    [Fact]
    public async Task Enrichment_Failure_Does_Not_Fail_The_Omdb_Match()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SaveTmdbCredentialAsync("tmdb-key");
        }

        app.Tmdb.ThrowOnLookup = true;

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var movieId = Assert.Single((await catalog.SearchAsync(new MovieQuery())).Items).Id;
            var result = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal("Ballerina", movie.Title);
            Assert.Null(movie.TrailerUrl);
            Assert.Null(movie.TmdbId);
            var credits = await catalog.GetMovieCreditsAsync(movieId);
            Assert.Contains(credits, c => c.Role == CreditRole.Actor && c.Person!.Name == "Ana de Armas" && c.Character is null);
        }

        // No TMDB key is also fine: OMDb-only match without enrichment.
        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SaveTmdbCredentialAsync(null);
        }

        app.Tmdb.ThrowOnLookup = false;
        app.Tmdb.TmdbIdsByImdbId[FakeOmdbClient.BallerinaId] = "550";
        app.Tmdb.Details["550"] = new TmdbMovie { TmdbId = "550", TrailerUrl = TrailerUrl };
        var findCallsBefore = app.Tmdb.FindCalls;
        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var movieId = Assert.Single((await scope.ServiceProvider.GetRequiredService<IMovieCatalogService>().SearchAsync(new MovieQuery())).Items).Id;
            var result = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);
            Assert.Equal(findCallsBefore, app.Tmdb.FindCalls);
        }
    }

    [Fact]
    public async Task On_Demand_Trailer_Lookup_Uses_Imdb_Id_And_Saves_The_Result()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, BallerinaFolder, BallerinaVideo);
        await AddFolderAsync(app);
        await ScanAsync(app);

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = Assert.Single((await catalog.SearchAsync(new MovieQuery())).Items).Id;
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

            // Saved before trailers existed: no trailer and no TMDB key yet.
            Assert.Equal(FetchOutcome.Matched, (await metadata.FetchAsync(movieId, force: true)).Outcome);
            var noKey = await metadata.GetTrailerAsync(movieId);
            Assert.False(noKey.Found);
            Assert.Contains("TMDB", noKey.Message);
        }

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SaveTmdbCredentialAsync("tmdb-key");
        }

        app.Tmdb.TmdbIdsByImdbId[FakeOmdbClient.BallerinaId] = "550";
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

            // TMDB matches the film but has no trailer.
            var none = await metadata.GetTrailerAsync(movieId);
            Assert.False(none.Found);
            Assert.Contains("no trailer", none.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, app.Tmdb.FindCalls);

            app.Tmdb.TrailerUrls["550"] = TrailerUrl;
            var found = await metadata.GetTrailerAsync(movieId);
            Assert.True(found.Found);
            Assert.Equal(TrailerUrl, found.TrailerUrl);
            Assert.Equal(TrailerUrl, (await catalog.GetMovieAsync(movieId))!.TrailerUrl);
            Assert.Equal("550", (await catalog.GetMovieAsync(movieId))!.TmdbId);
            Assert.Equal(2, app.Tmdb.TrailerCalls);

            // Second call uses the stored trailer without touching TMDB again.
            var again = await metadata.GetTrailerAsync(movieId);
            Assert.True(again.Found);
            Assert.Equal(TrailerUrl, again.TrailerUrl);
            Assert.Equal(2, app.Tmdb.TrailerCalls);
            Assert.Equal(2, app.Tmdb.FindCalls);
        }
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

    private sealed class RouteHandler(Func<HttpRequestMessage, string> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responder(request), Encoding.UTF8, "application/json")
            });
    }
}
