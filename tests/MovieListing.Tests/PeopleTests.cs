using System.Net;
using System.Text;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure;
using MovieListing.Infrastructure.Persistence;
using MovieListing.Infrastructure.Services;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class PeopleTests
{
    [Fact]
    public void PersonNames_Normalize_Split_And_Build_Credits()
    {
        Assert.Equal("jose alvarez", PersonNames.Normalize("  José   Álvarez "));
        Assert.Equal(string.Empty, PersonNames.Normalize("   "));
        Assert.Equal(["Ana", "B", "C"], PersonNames.Split("Ana, B, N/A, , C, ana").ToArray());

        var credits = PersonNames.FromNameLists("Dir A, Dir B", "Writer A", "Actor A, Actor B, Actor A");
        Assert.Equal(
            [
                new PersonCredit("Dir A", CreditRole.Director),
                new PersonCredit("Dir B", CreditRole.Director),
                new PersonCredit("Writer A", CreditRole.Writer),
                new PersonCredit("Actor A", CreditRole.Actor, Order: 0),
                new PersonCredit("Actor B", CreditRole.Actor, Order: 1)
            ],
            credits);
    }

    [Fact]
    public async Task Tmdb_Client_Parses_Structured_Cast_And_Key_Crew_Credits()
    {
        var cast = string.Join(",\n", Enumerable.Range(0, 13).Select(i =>
            i == 0
                ? """{ "name": "Leonardo DiCaprio", "character": "Dom Cobb", "order": 0 }"""
                : $$"""{ "name": "Actor {{i}}", "character": "Role {{i}}", "order": {{i}} }"""));
        var detailJson = $$"""
            {
              "id": 27205,
              "title": "Inception",
              "release_date": "2010-07-15",
              "credits": {
                "crew": [
                  { "name": "Christopher Nolan", "job": "Director" },
                  { "name": "Christopher Nolan", "job": "Screenplay" },
                  { "name": "Christopher Nolan", "job": "Story" },
                  { "name": "Christopher Nolan", "job": "Producer" },
                  { "name": "Emma Thomas", "job": "Executive Producer" },
                  { "name": "Hans Zimmer", "job": "Original Music Composer" },
                  { "name": "Wally Pfister", "job": "Director of Photography" },
                  { "name": "Lee Smith", "job": "Film Editor" },
                  { "name": "Some Gaffer", "job": "Gaffer" },
                  { "name": "No Job Person" }
                ],
                "cast": [
                  {{cast}}
                ]
              }
            }
            """;

        var client = new TmdbClient(new HttpClient(new JsonHandler(detailJson)) { BaseAddress = new Uri("https://api.themoviedb.org/3/") });
        var detail = await client.GetByTmdbIdAsync("v3-key", "27205");

        var director = Assert.Single(detail.Credits, c => c.Role == CreditRole.Director);
        Assert.Equal("Christopher Nolan", director.Name);

        var writer = Assert.Single(detail.Credits, c => c.Role == CreditRole.Writer);
        Assert.Equal("Christopher Nolan", writer.Name);
        Assert.Equal("Screenplay, Story", writer.Job);

        Assert.Equal(
            ["Christopher Nolan", "Emma Thomas"],
            detail.Credits.Where(c => c.Role == CreditRole.Producer).Select(c => c.Name).ToArray());
        Assert.Equal("Hans Zimmer", Assert.Single(detail.Credits, c => c.Role == CreditRole.Composer).Name);
        Assert.Equal("Wally Pfister", Assert.Single(detail.Credits, c => c.Role == CreditRole.Cinematographer).Name);
        Assert.Equal("Lee Smith", Assert.Single(detail.Credits, c => c.Role == CreditRole.Editor).Name);
        Assert.DoesNotContain(detail.Credits, c => c.Name is "Some Gaffer" or "No Job Person");

        var castCredits = detail.Credits.Where(c => c.Role == CreditRole.Actor).OrderBy(c => c.Order).ToList();
        Assert.Equal(13, castCredits.Count);
        Assert.Equal("Leonardo DiCaprio", castCredits[0].Name);
        Assert.Equal("Dom Cobb", castCredits[0].Character);
        Assert.Equal(0, castCredits[0].Order);
        Assert.Equal("Actor 12", castCredits[12].Name);
        Assert.Equal("Role 12", castCredits[12].Character);
        Assert.Equal(12, castCredits[12].Order);

        // The NFO-facing strings keep their previous shape: every writer/director, top 12 billed cast.
        Assert.Equal("Christopher Nolan", detail.Director);
        Assert.Equal("Christopher Nolan", detail.Writers);
        Assert.Equal(12, detail.Actors!.Split(", ").Length);
        Assert.DoesNotContain("Actor 12", detail.Actors);
    }

    [Fact]
    public void Nfo_Writes_And_Reads_People_Credits_With_Roles()
    {
        var metadata = new MovieMetadata
        {
            Title = "Test Film",
            Year = 2020,
            Credits =
            [
                new PersonCredit("Dir One", CreditRole.Director),
                new PersonCredit("Writer One", CreditRole.Writer),
                new PersonCredit("Actor B", CreditRole.Actor, Character: "Villain", Order: 1),
                new PersonCredit("Actor A", CreditRole.Actor, Character: "Hero", Order: 0),
                new PersonCredit("Producer One", CreditRole.Producer)
            ]
        };

        var bytes = NfoDocument.Write(metadata);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(bytes));
        var actors = xml.Root!.Elements("actor").ToList();
        Assert.Equal(["Actor A", "Actor B"], actors.Select(a => a.Element("name")!.Value).ToArray());
        Assert.Equal(["Hero", "Villain"], actors.Select(a => a.Element("role")!.Value).ToArray());
        Assert.Equal(["0", "1"], actors.Select(a => a.Element("order")!.Value).ToArray());
        Assert.Equal(["Dir One"], xml.Root!.Elements("director").Select(e => e.Value).ToArray());
        Assert.Equal(["Writer One"], xml.Root!.Elements("credits").Select(e => e.Value).ToArray());

        var parsed = NfoDocument.Parse(xml);
        Assert.NotNull(parsed);
        Assert.Equal(["Dir One", "Writer One", "Actor A", "Actor B"], parsed!.Credits.Select(c => c.Name).ToArray());
        Assert.Equal(
            [
                new PersonCredit("Dir One", CreditRole.Director),
                new PersonCredit("Writer One", CreditRole.Writer),
                new PersonCredit("Actor A", CreditRole.Actor, Character: "Hero", Order: 0),
                new PersonCredit("Actor B", CreditRole.Actor, Character: "Villain", Order: 1)
            ],
            parsed.Credits);
        Assert.Equal("Dir One", parsed.Director);
        Assert.Equal("Writer One", parsed.Writers);
        Assert.Equal("Actor A, Actor B", parsed.Actors);
    }

    [Fact]
    public void Nfo_Parses_Legacy_Actor_And_Writer_Tags_Into_Credits()
    {
        var document = XDocument.Parse("""
            <movie>
              <title>Legacy</title>
              <director>Old Director</director>
              <writer>Old Writer</writer>
              <actor><name>Legacy Actor</name></actor>
              <actor>Second Actor</actor>
            </movie>
            """);

        var parsed = NfoDocument.Parse(document);
        Assert.NotNull(parsed);
        Assert.Equal(
            [
                new PersonCredit("Old Director", CreditRole.Director),
                new PersonCredit("Old Writer", CreditRole.Writer),
                new PersonCredit("Legacy Actor", CreditRole.Actor, Order: 0),
                new PersonCredit("Second Actor", CreditRole.Actor, Order: 1)
            ],
            parsed!.Credits);
        Assert.Equal("Legacy Actor, Second Actor", parsed.Actors);
    }

    [Fact]
    public async Task Fetch_Indexes_People_For_Search_And_People_Filters()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Ballerina (2025)", "Ballerina.2025.mp4");
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Poster Clash (2023)", "Poster Clash.2023.mp4");
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Visal Adare (2024)", "Visal Adare.2024.mp4");
        await AddFolderAsync(app);
        await ScanAsync(app);
        await FetchAllAsync(app);

        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

        // Writer names were not searchable before people were indexed.
        var byWriter = await catalog.SearchAsync(new MovieQuery { Search = "hatten" });
        Assert.Equal("Ballerina", Assert.Single(byWriter.Items).Title);
        Assert.Equal(1, (await catalog.SearchAsync(new MovieQuery { Search = "some writer" })).TotalCount);
        Assert.Equal(1, (await catalog.SearchAsync(new MovieQuery { Search = "keanu" })).TotalCount);

        // People search returns the role breakdown and only looks inside the requested scope.
        var result = await catalog.SearchPeopleAsync("hatten", limit: 6);
        var writer = Assert.Single(result);
        Assert.Equal("Shay Hatten", writer.Name);
        Assert.Equal([CreditRole.Writer], writer.Roles);
        Assert.Equal(1, writer.MovieCount);
        Assert.Equal(1, writer.RoleCounts[CreditRole.Writer]);

        var len = Assert.Single(await catalog.SearchPeopleAsync("len wiseman"));
        var ana = Assert.Single(await catalog.SearchPeopleAsync("ana de"));
        Assert.Equal("Len Wiseman", len.Name);
        Assert.Equal("Ana de Armas", ana.Name);
        Assert.Empty(await catalog.SearchPeopleAsync("nobody here"));

        // Empty term lists the most-credited people in scope.
        Assert.NotEmpty(await catalog.SearchPeopleAsync(""));

        var libraries = await scope.ServiceProvider.GetRequiredService<ILibraryService>().GetLibrariesAsync();
        var libraryId = Assert.Single(libraries).Id;
        Assert.Contains(await catalog.SearchPeopleAsync("hatten", libraryId: libraryId), p => p.Id == writer.Id);
        var playlist = await scope.ServiceProvider.GetRequiredService<IPlaylistService>().CreatePlaylistAsync("Empty");
        Assert.Empty(await catalog.SearchPeopleAsync("hatten", playlistId: playlist.Id));

        var ballerina = Assert.Single((await catalog.SearchAsync(new MovieQuery { Search = "ballerina" })).Items);
        var credits = await catalog.GetMovieCreditsAsync(ballerina.Id);
        Assert.Equal(
            [
                (CreditRole.Director, "Len Wiseman"),
                (CreditRole.Writer, "Shay Hatten"),
                (CreditRole.Actor, "Ana de Armas"),
                (CreditRole.Actor, "Keanu Reeves"),
                (CreditRole.Actor, "Ian McShane")
            ],
            credits.Select(c => (c.Role, c.Person!.Name)).ToArray());

        // Single person and role-scoped filters.
        Assert.Equal(1, (await catalog.SearchAsync(new MovieQuery { PersonIds = [writer.Id] })).TotalCount);
        Assert.Equal(1, (await catalog.SearchAsync(new MovieQuery { PersonIds = [len.Id], Role = CreditRole.Director })).TotalCount);
        Assert.Equal(0, (await catalog.SearchAsync(new MovieQuery { PersonIds = [len.Id], Role = CreditRole.Actor })).TotalCount);

        // Several people must all be credited on the film: writer + actor of Ballerina match, a Poster Clash actor does not.
        var clashActor = Assert.Single(await catalog.SearchPeopleAsync("actor three"));
        Assert.Equal(1, (await catalog.SearchAsync(new MovieQuery { PersonIds = [writer.Id, ana.Id] })).TotalCount);
        Assert.Equal(0, (await catalog.SearchAsync(new MovieQuery { PersonIds = [writer.Id, clashActor.Id] })).TotalCount);

        // A role without a person means "films that have someone in this role".
        Assert.Equal(3, (await catalog.SearchAsync(new MovieQuery { Role = CreditRole.Director })).TotalCount);

        var person = await catalog.GetPersonAsync(ana.Id);
        Assert.NotNull(person);
        Assert.Equal("Ana de Armas", person!.Name);
        Assert.Equal(1, person.MovieCount);
        Assert.Equal(1, person.RoleCounts[CreditRole.Actor]);
        Assert.Null(await catalog.GetPersonAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Tmdb_Match_Stores_Full_Credits_And_Refresh_Replaces_Them_And_Cleans_Orphans()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = TestApp.CreateMovieFolder(app.LibraryDirectory, "Sinhala Night (2025)", "Sinhala Night.2025.mp4");
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SaveTmdbCredentialAsync("tmdb-key");
        }

        app.Tmdb.Details["777"] = new TmdbMovie
        {
            TmdbId = "777",
            Title = "Sinhala Night",
            Released = new DateOnly(2025, 2, 14),
            PosterUrl = "https://posters.test/tmdb.jpg",
            Director = "Nimal Perera",
            Writers = "Kamal Silva",
            Actors = "Actor One, Actor Two",
            Credits =
            [
                new PersonCredit("Nimal Perera", CreditRole.Director),
                new PersonCredit("Kamal Silva", CreditRole.Writer, Job: "Screenplay"),
                new PersonCredit("Actor One", CreditRole.Actor, Character: "Hero", Order: 0),
                new PersonCredit("Actor Two", CreditRole.Actor, Character: "Friend", Order: 1),
                new PersonCredit("Prod X", CreditRole.Producer),
                new PersonCredit("Comp Y", CreditRole.Composer)
            ]
        };

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;

            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var applied = await metadata.FetchAsync(movieId, force: true, MetadataSource.Tmdb, "777");
            Assert.Equal(FetchOutcome.Matched, applied.Outcome);

            var credits = await catalog.GetMovieCreditsAsync(movieId);
            Assert.Equal(
                [
                    (CreditRole.Director, "Nimal Perera"),
                    (CreditRole.Writer, "Kamal Silva"),
                    (CreditRole.Actor, "Actor One"),
                    (CreditRole.Actor, "Actor Two"),
                    (CreditRole.Producer, "Prod X"),
                    (CreditRole.Composer, "Comp Y")
                ],
                credits.Select(c => (c.Role, c.Person!.Name)).ToArray());
            var hero = credits.Single(c => c.Person!.Name == "Actor One");
            Assert.Equal("Hero", hero.Character);
            Assert.Equal(0, hero.Order);
            Assert.Equal("Screenplay", credits.Single(c => c.Role == CreditRole.Writer).Job);

            var producer = Assert.Single(await catalog.SearchPeopleAsync("prod x"));
            Assert.Equal([CreditRole.Producer], producer.Roles);
        }

        // TMDB's character is carried into the NFO so other servers keep it too.
        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal("Hero", nfo!.Credits.Single(c => c.Role == CreditRole.Actor && c.Name == "Actor One").Character);

        Guid nimalId, kamalId, prodId, compId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var before = await catalog.GetMovieCreditsAsync(movieId);
            nimalId = before.Single(c => c.Person!.Name == "Nimal Perera").PersonId;
            kamalId = before.Single(c => c.Person!.Name == "Kamal Silva").PersonId;
            prodId = before.Single(c => c.Person!.Name == "Prod X").PersonId;
            compId = before.Single(c => c.Person!.Name == "Comp Y").PersonId;
        }

        // The source now credits fewer people; refresh from the stored TMDB id.
        app.Tmdb.Details["777"] = new TmdbMovie
        {
            TmdbId = "777",
            Title = "Sinhala Night",
            Released = new DateOnly(2025, 2, 14),
            PosterUrl = "https://posters.test/tmdb.jpg",
            Director = "Nimal Perera",
            Actors = "Actor Two, Actor Three",
            Credits =
            [
                new PersonCredit("Nimal Perera", CreditRole.Director),
                new PersonCredit("Actor Two", CreditRole.Actor, Order: 0),
                new PersonCredit("Actor Three", CreditRole.Actor, Order: 1)
            ]
        };

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var refreshed = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, refreshed.Outcome);

            var after = await catalog.GetMovieCreditsAsync(movieId);
            Assert.Equal(
                [
                    (CreditRole.Director, "Nimal Perera"),
                    (CreditRole.Actor, "Actor Two"),
                    (CreditRole.Actor, "Actor Three")
                ],
                after.Select(c => (c.Role, c.Person!.Name)).ToArray());
            Assert.Equal(nimalId, after[0].PersonId);
            Assert.Null(await catalog.GetPersonAsync(kamalId));
            Assert.Null(await catalog.GetPersonAsync(prodId));
            Assert.Null(await catalog.GetPersonAsync(compId));
            Assert.Empty(await catalog.SearchPeopleAsync("kamal"));
        }

        using (var scope = app.Services.CreateScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieListingDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(
                ["actor three", "actor two", "nimal perera"],
                await db.People.OrderBy(p => p.NormalizedName).Select(p => p.NormalizedName).ToListAsync());
        }
    }

    [Fact]
    public async Task Startup_Backfill_Rebuilds_Credits_From_Saved_Name_Lists()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Ballerina (2025)", "Ballerina.2025.mp4");
        TestApp.CreateMovieFolder(app.LibraryDirectory, "Poster Clash (2023)", "Poster Clash.2023.mp4");
        await AddFolderAsync(app);
        await ScanAsync(app);
        await FetchAllAsync(app);

        // Simulate a catalog saved before People/MovieCredits existed: only the name columns remain.
        // Both films now share a director to cover one person credited on several films in the same batch.
        using (var scope = app.Services.CreateScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieListingDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            foreach (var movie in await db.Movies.ToListAsync())
            {
                movie.Director = "Shared Director";
                movie.Writers = "Shay Hatten";
            }

            await db.SaveChangesAsync();
            await db.MovieCredits.ExecuteDeleteAsync();
            await db.People.ExecuteDeleteAsync();
            Assert.Empty(await db.MovieCredits.ToListAsync());
        }

        await app.Services.InitializeMovieListingAsync();

        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var hatten = Assert.Single(await catalog.SearchPeopleAsync("hatten"));
            Assert.Equal([CreditRole.Writer], hatten.Roles);
            Assert.Equal(2, hatten.MovieCount);
            Assert.Equal(2, hatten.RoleCounts[CreditRole.Writer]);
            var shared = Assert.Single(await catalog.SearchPeopleAsync("shared director"));
            Assert.Equal([CreditRole.Director], shared.Roles);
            Assert.Equal(2, shared.MovieCount);

            var ballerina = Assert.Single((await catalog.SearchAsync(new MovieQuery { Search = "ballerina" })).Items);
            Assert.Equal(
                [
                    (CreditRole.Director, "Shared Director"),
                    (CreditRole.Writer, "Shay Hatten"),
                    (CreditRole.Actor, "Ana de Armas"),
                    (CreditRole.Actor, "Keanu Reeves"),
                    (CreditRole.Actor, "Ian McShane")
                ],
                (await catalog.GetMovieCreditsAsync(ballerina.Id)).Select(c => (c.Role, c.Person!.Name)).ToArray());
        }

        // Running startup again changes nothing and does not duplicate credits.
        await app.Services.InitializeMovieListingAsync();
        using (var scope = app.Services.CreateScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieListingDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(8, await db.MovieCredits.CountAsync());
            Assert.Equal(6, await db.People.CountAsync());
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

    private static async Task FetchAllAsync(TestApp app)
    {
        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
        var items = (await catalog.SearchAsync(new MovieQuery { Take = 240 })).Items;
        Assert.NotEmpty(items);
        foreach (var movie in items)
        {
            var result = await metadata.FetchAsync(movie.Id, force: true);
            Assert.Equal(FetchOutcome.Matched, result.Outcome);
        }
    }

    private sealed class JsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }
}
