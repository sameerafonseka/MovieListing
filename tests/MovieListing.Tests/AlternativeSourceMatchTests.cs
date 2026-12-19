using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Services;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class AlternativeSourceMatchTests
{
    private sealed record SourceMovie(string Title, string SinhalaTitle, string FolderName);

    private static readonly SourceMovie TmdbFilm = new(
        "Sinhala Night",
        "සිංහල රාත්‍රී",
        "Sinhala Night - සිංහල රාත්‍රී (2025)");

    private static readonly SourceMovie FilmsLkFilm = new(
        "Kasi",
        "කසී",
        "Kasi - කසී (2025)");

    [Fact]
    public async Task Tmdb_Match_Search_And_Apply_Saves_Metadata_And_Refresh_Uses_Tmdb()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = CreateFolder(app, TmdbFilm);
        await AddFolderAsync(app);
        await ScanAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SaveTmdbCredentialAsync("tmdb-key");
        }

        app.Tmdb.SearchResults["Sinhala Night"] =
        [
            new TmdbSearchItem("777", "Sinhala Night", TmdbFilm.SinhalaTitle, 2025, "https://posters.test/tmdb-search.jpg")
        ];
        app.Tmdb.Details["777"] = new TmdbMovie
        {
            TmdbId = "777",
            Title = "Sinhala Night",
            OriginalTitle = TmdbFilm.SinhalaTitle,
            Released = new DateOnly(2025, 2, 14),
            RuntimeMinutes = 118,
            Plot = "A new Sinhala film from TMDB.",
            RatedRaw = "PG",
            ParentalRating = ParentalRating.PG,
            Genres = ["Drama", "Romance"],
            Director = "Nimal Perera",
            Writers = "Kamal Silva",
            Actors = "Actor One, Actor Two",
            Language = "Sinhala",
            Country = "Sri Lanka",
            PosterUrl = "https://posters.test/tmdb.jpg",
            ImdbId = null,
            VoteAverage = 7.1,
            VoteCount = 20
        };

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
        }

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

            // OMDb cannot find this film.
            var omdbFetch = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Failed, omdbFetch.Outcome);
            var omdbCallsAfterFailedFetch = app.Omdb.SearchCalls;

            var candidates = await metadata.SearchAsync("Sinhala Night", 2025, MetadataSource.Tmdb);
            var candidate = Assert.Single(candidates);
            Assert.Equal(MetadataSource.Tmdb, candidate.Source);
            Assert.Equal("777", candidate.Key);
            Assert.Equal("Sinhala Night", candidate.Title);
            Assert.Equal(TmdbFilm.SinhalaTitle, candidate.OriginalTitle);
            Assert.Equal(2025, candidate.Year);
            Assert.Equal("https://posters.test/tmdb-search.jpg", candidate.PosterUrl);
            Assert.Equal("https://www.themoviedb.org/movie/777", MetadataSources.GetCandidateUrl(candidate));

            var applied = await metadata.FetchAsync(movieId, force: true, candidate.Source, candidate.Key);
            Assert.Equal(FetchOutcome.Matched, applied.Outcome);
            Assert.Contains("TMDB", applied.Message);
            Assert.Null(applied.Notice);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.NotNull(movie);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal("TMDB", movie.Source);
            Assert.Equal("777", movie.SourceId);
            Assert.Null(movie.ImdbId);
            Assert.Equal("Sinhala Night", movie.Title);
            Assert.Equal(TmdbFilm.SinhalaTitle, movie.OriginalTitle);
            Assert.Equal(2025, movie.Year);
            Assert.Equal(118, movie.RuntimeMinutes);
            Assert.Equal("Sinhala", movie.Language);
            Assert.Equal("Sri Lanka", movie.Country);
            Assert.Equal(ParentalRating.PG, movie.ParentalRating);
            Assert.Equal("poster.jpg", movie.PosterFileName);
            Assert.Equal(["Drama", "Romance"], movie.MovieGenres.Select(g => g.Name).OrderBy(g => g).ToArray());
            Assert.Equal(omdbCallsAfterFailedFetch, app.Omdb.SearchCalls);
            Assert.Equal(1, app.Tmdb.DetailCalls);
        }

        Assert.True(File.Exists(Path.Combine(folder, "movie.nfo")));
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));

        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal("Sinhala Night", nfo!.Title);
        Assert.Equal(TmdbFilm.SinhalaTitle, nfo.OriginalTitle);
        Assert.Equal(2025, nfo.Year);
        Assert.Equal(118, nfo.RuntimeMinutes);
        Assert.Equal("A new Sinhala film from TMDB.", nfo.Plot);
        Assert.Equal("Nimal Perera", nfo.Director);
        Assert.Equal("Kamal Silva", nfo.Writers);
        Assert.Equal("Actor One, Actor Two", nfo.Actors);
        Assert.Equal("Sinhala", nfo.Language);
        Assert.Equal("Sri Lanka", nfo.Country);
        Assert.Equal(ParentalRating.PG, nfo.ParentalRating);
        Assert.Null(nfo.ImdbId);
        Assert.Equal("777", nfo.TmdbId);

        var state = new MovieFileStore().ReadState(folder);
        Assert.Equal("TMDB", state.Source);
        Assert.Equal("777", state.SourceId);
        Assert.Null(state.ImdbId);
        Assert.True(state.IsManualMatch);

        // Refresh keeps using TMDB instead of reverting to an OMDb title search.
        var omdbCallsBeforeRefresh = app.Omdb.SearchCalls;
        app.Tmdb.Details["777"] = app.Tmdb.Details["777"] with { Plot = "Updated plot after refresh." };
        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var refresh = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, refresh.Outcome);
            Assert.Equal(2, app.Tmdb.DetailCalls);
            Assert.Equal(omdbCallsBeforeRefresh, app.Omdb.SearchCalls);
            Assert.Equal("Updated plot after refresh.", (await catalog.GetMovieAsync(movieId))!.Plot);
            var refreshedState = new MovieFileStore().ReadState(folder);
            Assert.Equal("TMDB", refreshedState.Source);
            Assert.Equal("777", refreshedState.SourceId);
        }
    }

    [Fact]
    public async Task Missing_Omdb_Film_Can_Be_Matched_With_FilmsLk_Without_Any_Api_Key()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        var folder = CreateFolder(app, FilmsLkFilm);
        await AddFolderAsync(app);
        await ScanAsync(app);
        const string pagePath = "/kasi-Sinhala-film-9999.html";

        app.FilmsLk.SearchResults["Kasi"] =
        [
            new FilmsLkSearchResult("Kasi", FilmsLkFilm.SinhalaTitle, 2025, "https://posters.test/kasi-search.jpg", pagePath)
        ];
        app.FilmsLk.Movies[pagePath] = new FilmsLkMovie(
            "Kasi",
            FilmsLkFilm.SinhalaTitle,
            2025,
            new DateOnly(2025, 1, 10),
            105,
            "https://posters.test/kasi.jpg",
            ["Drama"],
            "Plot from films.lk.",
            "Nimal Perera",
            "Kamal Silva",
            "Actor One, Actor Two",
            "Sinhala",
            "Sri Lanka",
            pagePath);

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SaveOmdbApiKeyAsync(null);
        }

        Guid movieId;
        using (var scope = app.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            movieId = (await catalog.SearchAsync(new MovieQuery())).Items.Single().Id;
        }

        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();

            var candidates = await metadata.SearchAsync("Kasi", 2025, MetadataSource.FilmsLk);
            var candidate = Assert.Single(candidates);
            Assert.Equal(MetadataSource.FilmsLk, candidate.Source);
            Assert.Equal(pagePath, candidate.Key);
            Assert.Equal(FilmsLkFilm.SinhalaTitle, candidate.OriginalTitle);
            Assert.Equal("https://www.films.lk/kasi-Sinhala-film-9999.html", MetadataSources.GetCandidateUrl(candidate));

            var applied = await metadata.FetchAsync(movieId, force: true, candidate.Source, candidate.Key);
            Assert.Equal(FetchOutcome.Matched, applied.Outcome);
            Assert.Contains("films.lk", applied.Message);

            var movie = await catalog.GetMovieAsync(movieId);
            Assert.NotNull(movie);
            Assert.Equal(MetadataState.Matched, movie!.State);
            Assert.Equal("films.lk", movie.Source);
            Assert.Equal(pagePath, movie.SourceId);
            Assert.Null(movie.ImdbId);
            Assert.Equal("Kasi", movie.Title);
            Assert.Equal(FilmsLkFilm.SinhalaTitle, movie.OriginalTitle);
            Assert.Equal(2025, movie.Year);
            Assert.Equal(105, movie.RuntimeMinutes);
            Assert.Equal("Sinhala", movie.Language);
            Assert.Equal("Sri Lanka", movie.Country);
            Assert.Equal("Nimal Perera", movie.Director);
            Assert.Equal("Kamal Silva", movie.Writers);
            Assert.Equal("Actor One, Actor Two", movie.Actors);
            Assert.Equal("poster.jpg", movie.PosterFileName);
            Assert.Equal(["Drama"], movie.MovieGenres.Select(g => g.Name).ToArray());
            Assert.Equal(1, app.FilmsLk.SearchCalls);
            Assert.Equal(1, app.FilmsLk.MovieDetailCalls);
            Assert.Equal(0, app.Omdb.SearchCalls);
        }

        var nfo = NfoDocument.ParseFile(Path.Combine(folder, "movie.nfo"));
        Assert.NotNull(nfo);
        Assert.Equal("Kasi", nfo!.Title);
        Assert.Equal(FilmsLkFilm.SinhalaTitle, nfo.OriginalTitle);
        Assert.Equal(2025, nfo.Year);
        Assert.Equal(105, nfo.RuntimeMinutes);
        Assert.Equal("Plot from films.lk.", nfo.Plot);
        Assert.Equal("Drama", Assert.Single(nfo.Genres));
        Assert.Equal("Nimal Perera", nfo.Director);
        Assert.Equal("Kamal Silva", nfo.Writers);
        Assert.Equal("Actor One, Actor Two", nfo.Actors);
        Assert.Equal("Sinhala", nfo.Language);
        Assert.Equal("Sri Lanka", nfo.Country);
        Assert.Null(nfo.ImdbId);
        Assert.Null(nfo.TmdbId);
        Assert.Equal(StubPosterHandler.JpegBytes, await File.ReadAllBytesAsync(Path.Combine(folder, "poster.jpg")));

        var state = new MovieFileStore().ReadState(folder);
        Assert.Equal("films.lk", state.Source);
        Assert.Equal(pagePath, state.SourceId);
        Assert.True(state.IsManualMatch);

        // Refresh uses the same films.lk film page, without any API key.
        app.FilmsLk.Movies[pagePath] = app.FilmsLk.Movies[pagePath] with { Plot = "Updated films.lk plot." };
        using (var scope = app.Services.CreateScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
            var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
            var refresh = await metadata.FetchAsync(movieId, force: true);
            Assert.Equal(FetchOutcome.Matched, refresh.Outcome);
            Assert.Equal(2, app.FilmsLk.MovieDetailCalls);
            Assert.Equal(1, app.FilmsLk.SearchCalls);
            Assert.Equal(0, app.Omdb.SearchCalls);
            var refreshed = await catalog.GetMovieAsync(movieId);
            Assert.Equal("Updated films.lk plot.", refreshed!.Plot);
            Assert.Equal("films.lk", refreshed.Source);
            Assert.Equal(pagePath, refreshed.SourceId);
        }
    }

    [Fact]
    public async Task Tmdb_Search_Without_A_Key_Explains_What_Is_Missing()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => metadata.SearchAsync("Sinhala Night", 2025, MetadataSource.Tmdb));
        Assert.Contains("TMDB", error.Message);
        Assert.Contains("Settings", error.Message);
    }

    [Fact]
    public async Task Tmdb_Search_Accepts_Movie_Links_And_Ids()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        using (var setupScope = app.Services.CreateScope())
        {
            await setupScope.ServiceProvider.GetRequiredService<ISettingsService>().SaveTmdbCredentialAsync("tmdb-key");
        }

        app.Tmdb.Details["777"] = new TmdbMovie
        {
            TmdbId = "777",
            Title = "Sinhala Night",
            OriginalTitle = TmdbFilm.SinhalaTitle,
            Released = new DateOnly(2025, 2, 14),
            PosterUrl = "https://posters.test/tmdb.jpg",
            ImdbId = FakeOmdbClient.SinhalaFilmId
        };

        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

        var byLink = await metadata.SearchAsync(
            "https://www.themoviedb.org/movie/777-sinhala-night?language=en-US", 1999, MetadataSource.Tmdb);
        var candidate = Assert.Single(byLink);
        Assert.Equal(MetadataSource.Tmdb, candidate.Source);
        Assert.Equal("777", candidate.Key);
        Assert.Equal("Sinhala Night", candidate.Title);
        Assert.Equal(TmdbFilm.SinhalaTitle, candidate.OriginalTitle);
        Assert.Equal(2025, candidate.Year);
        Assert.Equal("https://posters.test/tmdb.jpg", candidate.PosterUrl);
        Assert.Equal(FakeOmdbClient.SinhalaFilmId, candidate.ImdbId);
        Assert.Equal("https://www.themoviedb.org/movie/777", MetadataSources.GetCandidateUrl(candidate));
        Assert.Equal(1, app.Tmdb.DetailCalls);
        Assert.Equal(0, app.Tmdb.SearchCalls);

        var byId = await metadata.SearchAsync("777", null, MetadataSource.Tmdb);
        Assert.Single(byId);
        Assert.Equal(2, app.Tmdb.DetailCalls);
        Assert.Equal(0, app.Tmdb.SearchCalls);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => metadata.SearchAsync("https://www.themoviedb.org/tv/1399", null, MetadataSource.Tmdb));
        Assert.Contains("TMDB", error.Message);
        Assert.Equal(2, app.Tmdb.DetailCalls);
    }

    [Fact]
    public async Task FilmsLk_Search_Accepts_Film_Page_Links()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        const string pagePath = "/kasi-Sinhala-film-9999.html";
        app.FilmsLk.Movies[pagePath] = new FilmsLkMovie(
            "Kasi",
            FilmsLkFilm.SinhalaTitle,
            2025,
            new DateOnly(2025, 1, 10),
            105,
            "https://posters.test/kasi.jpg",
            ["Drama"],
            "Plot from films.lk.",
            "Nimal Perera",
            "Kamal Silva",
            "Actor One, Actor Two",
            "Sinhala",
            "Sri Lanka",
            pagePath);

        using var scope = app.Services.CreateScope();
        var metadata = scope.ServiceProvider.GetRequiredService<IMovieMetadataService>();

        var byLink = await metadata.SearchAsync(
            "https://www.films.lk/kasi-Sinhala-film-9999.html", 1999, MetadataSource.FilmsLk);
        var candidate = Assert.Single(byLink);
        Assert.Equal(MetadataSource.FilmsLk, candidate.Source);
        Assert.Equal(pagePath, candidate.Key);
        Assert.Equal("Kasi", candidate.Title);
        Assert.Equal(FilmsLkFilm.SinhalaTitle, candidate.OriginalTitle);
        Assert.Equal(2025, candidate.Year);
        Assert.Equal("https://posters.test/kasi.jpg", candidate.PosterUrl);
        Assert.Equal("https://www.films.lk/kasi-Sinhala-film-9999.html", MetadataSources.GetCandidateUrl(candidate));
        Assert.Equal(1, app.FilmsLk.MovieDetailCalls);
        Assert.Equal(0, app.FilmsLk.SearchCalls);

        var byPath = await metadata.SearchAsync(pagePath, null, MetadataSource.FilmsLk);
        Assert.Single(byPath);
        Assert.Equal(2, app.FilmsLk.MovieDetailCalls);
        Assert.Equal(0, app.FilmsLk.SearchCalls);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => metadata.SearchAsync("https://www.films.lk/films.php", null, MetadataSource.FilmsLk));
        Assert.Contains("films.lk", error.Message);
        Assert.Equal(2, app.FilmsLk.MovieDetailCalls);
    }

    [Fact]
    public async Task Saving_Tmdb_Credential_Keeps_Omdb_Key_And_Vice_Versa()
    {
        using var temp = new TempDirectory();
        await using var app = await TestApp.CreateAsync(temp);
        using var scope = app.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();

        Assert.Equal("test-key", await settings.GetOmdbApiKeyAsync());
        await settings.SaveTmdbCredentialAsync("tmdb-secret-token");
        Assert.Equal("test-key", await settings.GetOmdbApiKeyAsync());
        Assert.Equal("tmdb-secret-token", await settings.GetTmdbCredentialAsync());

        var tmdbState = await settings.GetTmdbKeyStateAsync();
        Assert.True(tmdbState.HasKey);
        Assert.Equal("••••••••oken", tmdbState.MaskedKey);

        await settings.SaveOmdbApiKeyAsync("new-omdb-key");
        Assert.Equal("new-omdb-key", await settings.GetOmdbApiKeyAsync());
        Assert.Equal("tmdb-secret-token", await settings.GetTmdbCredentialAsync());

        await settings.SaveTmdbCredentialAsync(null);
        Assert.Null(await settings.GetTmdbCredentialAsync());
        Assert.False((await settings.GetTmdbKeyStateAsync()).HasKey);
        Assert.Equal("new-omdb-key", await settings.GetOmdbApiKeyAsync());
    }

    [Fact]
    public async Task Tmdb_Client_Uses_Api_Key_For_V3_And_Bearer_For_Read_Token()
    {
        const string searchJson = """
            {
              "page": 1,
              "results": [
                {
                  "id": 777,
                  "title": "Sinhala Night",
                  "original_title": "සිංහල රාත්‍රී",
                  "release_date": "2025-02-14",
                  "poster_path": "/kasi.jpg"
                }
              ]
            }
            """;
        const string detailJson = """
            {
              "id": 777,
              "title": "Sinhala Night",
              "original_title": "සිංහල රාත්‍රී",
              "release_date": "2025-02-14",
              "runtime": 118,
              "overview": "A new Sinhala film.",
              "poster_path": "/kasi.jpg",
              "original_language": "si",
              "spoken_languages": [{ "english_name": "Sinhala", "name": "සිංහල" }],
              "production_countries": [{ "name": "Sri Lanka" }],
              "genres": [{ "id": 1, "name": "Drama" }, { "id": 2, "name": "Romance" }],
              "credits": {
                "crew": [
                  { "name": "Nimal Perera", "job": "Director" },
                  { "name": "Kamal Silva", "job": "Screenplay" },
                  { "name": "Kamal Silva", "job": "Writer" }
                ],
                "cast": [
                  { "name": "Actor One" },
                  { "name": "Actor Two" }
                ]
              },
              "external_ids": { "imdb_id": "tt7654321" },
              "release_dates": {
                "results": [
                  { "iso_3166_1": "US", "release_dates": [{ "certification": "PG-13" }] }
                ]
              },
              "vote_average": 7.1,
              "vote_count": 20
            }
            """;

        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("/search/movie", StringComparison.Ordinal) ? searchJson : detailJson);
        var client = new TmdbClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.themoviedb.org/3/") });

        var results = await client.SearchAsync("v3-api-key", "Sinhala Night", 2025);
        var item = Assert.Single(results);
        Assert.Equal("777", item.TmdbId);
        Assert.Equal("Sinhala Night", item.Title);
        Assert.Equal("සිංහල රාත්‍රී", item.OriginalTitle);
        Assert.Equal(2025, item.Year);
        Assert.Equal("https://image.tmdb.org/t/p/w500/kasi.jpg", item.PosterUrl);
        Assert.Contains("api_key=v3-api-key", handler.Requests[0].Url);
        Assert.Null(handler.Requests[0].Authorization);

        const string bearerToken = "eyJhbGciOiJIUzI1NiJ9.payload.signature";
        var detail = await client.GetByTmdbIdAsync(bearerToken, "777");
        Assert.Equal("777", detail.TmdbId);
        Assert.Equal("Sinhala Night", detail.Title);
        Assert.Equal("සිංහල රාත්‍රී", detail.OriginalTitle);
        Assert.Equal(new DateOnly(2025, 2, 14), detail.Released);
        Assert.Equal(118, detail.RuntimeMinutes);
        Assert.Equal("A new Sinhala film.", detail.Plot);
        Assert.Equal(["Drama", "Romance"], detail.Genres);
        Assert.Equal("Nimal Perera", detail.Director);
        Assert.Equal("Kamal Silva", detail.Writers);
        Assert.Equal("Actor One, Actor Two", detail.Actors);
        Assert.Equal("Sinhala", detail.Language);
        Assert.Equal("Sri Lanka", detail.Country);
        Assert.Equal("https://image.tmdb.org/t/p/w500/kasi.jpg", detail.PosterUrl);
        Assert.Equal("tt7654321", detail.ImdbId);
        Assert.Equal("PG-13", detail.RatedRaw);
        Assert.Equal(ParentalRating.PG13, detail.ParentalRating);
        Assert.Equal(7.1, detail.VoteAverage);
        Assert.Equal(20, detail.VoteCount);
        Assert.Equal($"Bearer {bearerToken}", handler.Requests[1].Authorization);
        Assert.DoesNotContain("api_key=", handler.Requests[1].Url);
    }

    [Fact]
    public void FilmsLk_Movie_Page_Parser_Reads_Metadata()
    {
        const string html = """
            <!doctype html>
            <html>
            <body>
              <section class="film-hero">
                <div class="film-hero__poster">
                  <img src="/uploads/films/profiles/small/Visal-Adare-sri-lanka-Sinhala-film-2481.jpg" alt="Visal Adare">
                </div>
                <div class="film-hero__info">
                  <h1 class="film-hero__title">Visal Adare</h1>
                  <p class="film-hero__sinhala">විසල් ආදරේ</p>
                  <p class="film-hero__meta">Film No: <strong>1402</strong> &middot; Released: <strong>03 May 2024</strong></p>
                </div>
              </section>
              <div class="summary-grid">
                <div class="summary-grid__row"><span>Movie Group</span><strong>Sinhala</strong></div>
                <div class="summary-grid__row"><span>Category</span><strong>Drama, Romance</strong></div>
                <div class="summary-grid__row"><span>Released Date</span><strong>03 May 2024</strong></div>
              </div>
              <div class="summary-headline">
                <span class="summary-headline__item">
                  <span class="summary-headline__role">Main Actor:</span>
                  <a href="/a">Sachin Liyanage</a>
                </span>
                <span class="summary-headline__item">
                  <span class="summary-headline__role">Main Actress:</span>
                  <a href="/b">Dinakshie Priyasad</a>
                </span>
                <span class="summary-headline__item">
                  <span class="summary-headline__role">Director:</span>
                  <a href="/c">Wasawa Baduge</a>
                </span>
              </div>
              <p class="film-description">A Sinhala-language <strong>romance</strong>.<br />Second line.</p>
              <div class="people-grid">
                <a class="people-card"><div class="people-card__name">Nimesh Weeranga</div></a>
              </div>
              <div class="crew-list">
                <a class="crew-row">
                  <span class="crew-row__role">Screenplay</span>
                  <span class="crew-row__name">Dilshi Thathsarani</span>
                </a>
                <a class="crew-row">
                  <span class="crew-row__role">Director</span>
                  <span class="crew-row__name">Wasawa Baduge</span>
                </a>
              </div>
            </body>
            </html>
            """;

        var movie = FilmsLkMoviePageParser.Parse(
            html,
            new Uri("https://www.films.lk/"),
            "/visal-adare-Sinhala-film-2481.html");

        Assert.NotNull(movie);
        Assert.Equal("Visal Adare", movie!.Title);
        Assert.Equal("විසල් ආදරේ", movie.SinhalaTitle);
        Assert.Equal(2024, movie.Year);
        Assert.Equal(new DateOnly(2024, 5, 3), movie.Released);
        Assert.Null(movie.RuntimeMinutes);
        Assert.Equal("https://www.films.lk/uploads/films/profiles/small/Visal-Adare-sri-lanka-Sinhala-film-2481.jpg", movie.PosterUrl);
        Assert.Equal(["Drama", "Romance"], movie.Genres);
        Assert.Equal("A Sinhala-language romance. Second line.", movie.Plot);
        Assert.Equal("Wasawa Baduge", movie.Director);
        Assert.Equal("Dilshi Thathsarani", movie.Writers);
        Assert.Equal("Sachin Liyanage, Dinakshie Priyasad, Nimesh Weeranga", movie.Actors);
        Assert.Equal("Sinhala", movie.Language);
        Assert.Equal("Sri Lanka", movie.Country);
        Assert.Equal("/visal-adare-Sinhala-film-2481.html", movie.PagePath);
    }

    private static string CreateFolder(TestApp app, SourceMovie film)
    {
        return TestApp.CreateMovieFolder(app.LibraryDirectory, film.FolderName, film.FolderName + ".mp4");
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

    private sealed class RecordingHandler(Func<HttpRequestMessage, string> responder) : HttpMessageHandler
    {
        public List<(string Url, string? Authorization)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri?.ToString() ?? string.Empty, request.Headers.Authorization?.ToString()));
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responder(request), Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }
}
