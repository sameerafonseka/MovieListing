using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; }

    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MovieListing.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // A SQLite handle can outlive the test process briefly on Windows. Temp files are harmless.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class TestApp : IAsyncDisposable
{
    private TestApp(
        ServiceProvider services,
        string appDataDirectory,
        string libraryDirectory,
        FakeOmdbClient omdb,
        FakeTmdbClient tmdb,
        FakeFilmsLkPosterFinder filmsLk,
        FakeImdbTitleFactsClient imdb,
        FakeImdbTitleClient imdbTitles,
        FakeImdbParentsGuideClient parentsGuide,
        StubPosterHandler posterHandler)
    {
        Services = services;
        AppDataDirectory = appDataDirectory;
        LibraryDirectory = libraryDirectory;
        Omdb = omdb;
        Tmdb = tmdb;
        FilmsLk = filmsLk;
        Imdb = imdb;
        ImdbTitles = imdbTitles;
        ParentsGuide = parentsGuide;
        PosterHandler = posterHandler;
    }

    public ServiceProvider Services { get; }
    public string AppDataDirectory { get; }
    public string LibraryDirectory { get; }
    public FakeOmdbClient Omdb { get; }
    public FakeTmdbClient Tmdb { get; }
    public FakeFilmsLkPosterFinder FilmsLk { get; }
    public FakeImdbTitleFactsClient Imdb { get; }
    public FakeImdbTitleClient ImdbTitles { get; }
    public FakeImdbParentsGuideClient ParentsGuide { get; }
    public StubPosterHandler PosterHandler { get; }

    public static Task<TestApp> CreateAsync(TempDirectory temp) => CreateAsyncWithOmdbAsync(temp, new FakeOmdbClient());

    public static async Task<TestApp> CreateAsyncWithOmdbAsync(
        TempDirectory temp,
        FakeOmdbClient fakeOmdb,
        string appDataFolderName = "appdata",
        string[]? pathMappings = null)
    {
        var appData = Path.Combine(temp.Path, appDataFolderName);
        var library = Path.Combine(temp.Path, "library");
        Directory.CreateDirectory(library);
        Directory.CreateDirectory(appData);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMovieListing(options =>
        {
            options.AppDataDirectory = appData;
            options.DefaultLibraryPath = library;
            options.OmdbBaseUrl = "https://omdb.test.invalid/";
            options.PathMappings = pathMappings ?? [];
        });
        // Replace the network clients with deterministic test doubles registered after the real ones.
        services.AddSingleton<IOmdbClient>(fakeOmdb);
        var fakeTmdb = new FakeTmdbClient();
        services.AddSingleton<ITmdbClient>(fakeTmdb);
        var fakeFilmsLk = new FakeFilmsLkPosterFinder();
        services.AddSingleton<IFilmsLkPosterFinder>(fakeFilmsLk);
        services.AddSingleton<IFilmsLkClient>(fakeFilmsLk);
        var fakeImdbFacts = new FakeImdbTitleFactsClient();
        services.AddSingleton<IImdbTitleFactsClient>(fakeImdbFacts);
        var fakeImdbTitles = new FakeImdbTitleClient();
        services.AddSingleton<IImdbTitleClient>(fakeImdbTitles);
        var fakeParentsGuide = new FakeImdbParentsGuideClient();
        services.AddSingleton<IImdbParentsGuideClient>(fakeParentsGuide);
        var posterHandler = new StubPosterHandler();
        services.AddSingleton(new PosterDownloader(new HttpClient(posterHandler)));

        var provider = services.BuildServiceProvider();
        await provider.InitializeMovieListingAsync();

        using (var scope = provider.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.SaveOmdbApiKeyAsync("test-key");
        }

        return new TestApp(provider, appData, library, fakeOmdb, fakeTmdb, fakeFilmsLk, fakeImdbFacts, fakeImdbTitles, fakeParentsGuide, posterHandler);
    }

    public static string CreateMovieFolder(string library, string folderName, string videoFileName, string? existingNfo = null, byte[]? existingPoster = null)
    {
        var folder = Path.Combine(library, folderName);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, videoFileName), new byte[2048]);
        if (existingNfo is not null)
        {
            File.WriteAllText(Path.Combine(folder, "movie.nfo"), existingNfo);
        }

        if (existingPoster is not null)
        {
            File.WriteAllBytes(Path.Combine(folder, "poster.jpg"), existingPoster);
        }

        // Files like these exist in real YTS folders and must never be mistaken for our poster.
        File.WriteAllText(Path.Combine(folder, "www.YTS.MX.jpg"), "site logo");
        return folder;
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
    }
}

internal sealed class FakeOmdbClient : IOmdbClient
{
    public const string BallerinaId = "tt1000001";
    public const string ExistingFilmId = "tt2000002";
    public const string PosterClashId = "tt3000003";
    public const string SinhalaFilmId = "tt4000004";

    public Dictionary<string, List<OmdbSearchItem>> SearchResults { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ballerina"] = [new OmdbSearchItem("Ballerina", 2025, BallerinaId, "https://posters.test/ballerina.jpg")],
        ["Existing Film"] = [new OmdbSearchItem("Existing Film", 2024, ExistingFilmId, "https://posters.test/existing.jpg")],
        ["Poster Clash"] = [new OmdbSearchItem("Poster Clash", 2023, PosterClashId, "https://posters.test/clash.jpg")],
        ["Visal Adare"] = [new OmdbSearchItem("Visal Adare", 2024, SinhalaFilmId, "https://posters.test/visal.jpg")]
    };

    public int SearchCalls { get; private set; }
    public int DetailCalls { get; private set; }

    public Dictionary<string, OmdbMovie> Details { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [BallerinaId] = new OmdbMovie
        {
            ImdbId = BallerinaId,
            Title = "Ballerina",
            Year = "2025",
            Released = new DateOnly(2025, 6, 6),
            RuntimeMinutes = 124,
            RatedRaw = "R",
            ParentalRating = ParentalRating.R,
            Genres = ["Action", "Thriller"],
            Director = "Len Wiseman",
            Writers = "Shay Hatten",
            Actors = "Ana de Armas, Keanu Reeves, Ian McShane",
            Plot = "A ballerina hunts the people who killed her family.",
            Language = "English",
            Country = "United States",
            Awards = "1 nomination",
            PosterUrl = "https://posters.test/ballerina.jpg",
            ImdbRating = 6.9,
            ImdbVotes = 42000
        },
        [ExistingFilmId] = new OmdbMovie
        {
            ImdbId = ExistingFilmId,
            Title = "Existing Film",
            Year = "2024",
            Released = new DateOnly(2024, 3, 15),
            RuntimeMinutes = 110,
            RatedRaw = "PG-13",
            ParentalRating = ParentalRating.PG13,
            Genres = ["Drama", "Mystery"],
            Director = "New Director",
            Writers = "New Writer",
            Actors = "Actor One, Actor Two",
            Plot = "Fresh plot from OMDb.",
            Language = "English",
            Country = "United Kingdom",
            PosterUrl = "https://posters.test/existing.jpg",
            ImdbRating = 7.2,
            ImdbVotes = 12000
        },
        [PosterClashId] = new OmdbMovie
        {
            ImdbId = PosterClashId,
            Title = "Poster Clash",
            Year = "2023",
            Released = new DateOnly(2023, 9, 22),
            RuntimeMinutes = 98,
            RatedRaw = "PG",
            ParentalRating = ParentalRating.PG,
            Genres = ["Comedy"],
            Director = "Some Director",
            Writers = "Some Writer",
            Actors = "Actor Three",
            Plot = "A film with its own poster already in place.",
            Language = "English",
            Country = "Canada",
            PosterUrl = "https://posters.test/clash.jpg",
            ImdbRating = 7.8,
            ImdbVotes = 5000
        },
        [SinhalaFilmId] = new OmdbMovie
        {
            ImdbId = SinhalaFilmId,
            Title = "Visal Adare",
            Year = "2024",
            Released = new DateOnly(2024, 5, 3),
            RuntimeMinutes = 120,
            Genres = ["Drama", "Romance"],
            Director = "Wasawa Baduge",
            Actors = "Sachin Liyanage, Dinakshie Priyasad",
            Plot = "A Sinhala-language romance.",
            Language = "Sinhala",
            Country = "Sri Lanka",
            PosterUrl = "https://posters.test/visal.jpg",
            ImdbRating = 6.1,
            ImdbVotes = 88
        }
    };

    public Task<IReadOnlyList<OmdbSearchItem>> SearchAsync(string apiKey, string title, int? year, CancellationToken ct = default)
    {
        SearchCalls++;
        if (SearchResults.TryGetValue(title.Trim(), out var items))
        {
            return Task.FromResult<IReadOnlyList<OmdbSearchItem>>(items);
        }

        throw new OmdbException(OmdbErrorKind.NotFound, "OMDb has no match for that title.");
    }

    public Task<OmdbMovie> GetByImdbIdAsync(string apiKey, string imdbId, CancellationToken ct = default)
    {
        DetailCalls++;
        if (Details.TryGetValue(imdbId, out var movie))
        {
            return Task.FromResult(movie);
        }

        throw new OmdbException(OmdbErrorKind.NotFound, "OMDb has no match for that title.");
    }

    public Task<OmdbTestResult> TestApiKeyAsync(string apiKey, CancellationToken ct = default) =>
        Task.FromResult(new OmdbTestResult(true, "OMDb accepted the key."));
}

internal sealed class FakeTmdbClient : ITmdbClient
{
    public Dictionary<string, List<TmdbSearchItem>> SearchResults { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, TmdbMovie> Details { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> TmdbIdsByImdbId { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> TrailerUrls { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int SearchCalls { get; private set; }
    public int DetailCalls { get; private set; }
    public int FindCalls { get; private set; }
    public int TrailerCalls { get; private set; }

    /// <summary>When set, every lookup fails with a TMDB network error to test failure isolation.</summary>
    public bool ThrowOnLookup { get; set; }

    public Task<IReadOnlyList<TmdbSearchItem>> SearchAsync(string credential, string title, int? year, CancellationToken ct = default)
    {
        SearchCalls++;
        if (ThrowOnLookup)
        {
            throw new TmdbException(TmdbErrorKind.Network, "TMDB is unavailable.");
        }

        if (SearchResults.TryGetValue(title.Trim(), out var items))
        {
            return Task.FromResult<IReadOnlyList<TmdbSearchItem>>(items);
        }

        throw new TmdbException(TmdbErrorKind.NotFound, "TMDB has no match for that title.");
    }

    public Task<TmdbMovie> GetByTmdbIdAsync(string credential, string tmdbId, CancellationToken ct = default)
    {
        DetailCalls++;
        if (ThrowOnLookup)
        {
            throw new TmdbException(TmdbErrorKind.Network, "TMDB is unavailable.");
        }

        if (Details.TryGetValue(tmdbId, out var movie))
        {
            return Task.FromResult(movie);
        }

        throw new TmdbException(TmdbErrorKind.NotFound, "TMDB has no match for that title.");
    }

    public Task<TmdbTestResult> TestCredentialAsync(string credential, CancellationToken ct = default) =>
        Task.FromResult(new TmdbTestResult(true, "TMDB accepted the key."));

    public Task<string?> FindMovieIdByImdbIdAsync(string credential, string imdbId, CancellationToken ct = default)
    {
        FindCalls++;
        if (ThrowOnLookup)
        {
            throw new TmdbException(TmdbErrorKind.Network, "TMDB is unavailable.");
        }

        if (TmdbIdsByImdbId.TryGetValue(imdbId, out var id))
        {
            return Task.FromResult<string?>(id);
        }

        var matched = Details.Values.FirstOrDefault(d =>
            string.Equals(d.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(d.TmdbId));
        return Task.FromResult<string?>(matched?.TmdbId);
    }

    public Task<string?> GetTrailerUrlAsync(string credential, string tmdbId, CancellationToken ct = default)
    {
        TrailerCalls++;
        if (ThrowOnLookup)
        {
            throw new TmdbException(TmdbErrorKind.Network, "TMDB is unavailable.");
        }

        if (TrailerUrls.TryGetValue(tmdbId, out var url))
        {
            return Task.FromResult<string?>(url);
        }

        if (Details.TryGetValue(tmdbId, out var movie) && !string.IsNullOrWhiteSpace(movie.TrailerUrl))
        {
            return Task.FromResult<string?>(movie.TrailerUrl);
        }

        return Task.FromResult<string?>(null);
    }
}

internal sealed class FakeFilmsLkPosterFinder : IFilmsLkPosterFinder, IFilmsLkClient
{
    public Dictionary<string, string> PosterUrls { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Queries { get; } = [];
    public Dictionary<string, List<FilmsLkSearchResult>> SearchResults { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FilmsLkMovie> Movies { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int SearchCalls { get; private set; }
    public int MovieDetailCalls { get; private set; }

    public Task<string?> FindPosterUrlAsync(string title, string? sinhalaTitle, int? year, CancellationToken ct = default)
    {
        Queries.Add(title);
        if (PosterUrls.TryGetValue(title, out var url))
        {
            return Task.FromResult<string?>(url);
        }

        if (sinhalaTitle is not null && PosterUrls.TryGetValue(sinhalaTitle, out var sinhalaUrl))
        {
            return Task.FromResult<string?>(sinhalaUrl);
        }

        return Task.FromResult<string?>(null);
    }

    public Task<IReadOnlyList<FilmsLkSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        SearchCalls++;
        return Task.FromResult<IReadOnlyList<FilmsLkSearchResult>>(
            SearchResults.TryGetValue(query.Trim(), out var results) ? results : []);
    }

    public Task<FilmsLkMovie?> GetMovieAsync(string pagePath, CancellationToken ct = default)
    {
        MovieDetailCalls++;
        return Task.FromResult(Movies.TryGetValue(pagePath, out var movie) ? movie : null);
    }
}

internal sealed class FakeImdbTitleFactsClient : IImdbTitleFactsClient
{
    public Dictionary<string, ImdbTitleFacts> Facts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Queries { get; } = [];

    public Task<ImdbTitleFacts?> GetAsync(string imdbId, CancellationToken ct = default)
    {
        Queries.Add(imdbId);
        return Task.FromResult(Facts.TryGetValue(imdbId, out var facts) ? facts : null);
    }
}

internal sealed class FakeImdbTitleClient : IImdbTitleClient
{
    public Dictionary<string, ImdbTitle> Titles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Queries { get; } = [];

    public Task<ImdbTitle?> GetTitleAsync(string imdbId, CancellationToken ct = default)
    {
        Queries.Add(imdbId);
        return Task.FromResult(Titles.TryGetValue(imdbId, out var title) ? title : null);
    }
}

internal sealed class FakeImdbParentsGuideClient : IImdbParentsGuideClient
{
    public Dictionary<string, ParentsGuideRatings> Guides { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [FakeOmdbClient.BallerinaId] = new ParentsGuideRatings(ContentSeverity.None, ContentSeverity.Severe)
    };

    public Task<ParentsGuideRatings?> GetAsync(string imdbId, CancellationToken ct = default)
    {
        if (Guides.TryGetValue(imdbId, out var guide))
        {
            return Task.FromResult<ParentsGuideRatings?>(guide);
        }

        return Task.FromResult<ParentsGuideRatings?>(null);
    }
}

internal sealed class StubPosterHandler : HttpMessageHandler
{
    private readonly object _gate = new();

    public static byte[] JpegBytes { get; } = CreateJpeg();

    /// <summary>Every poster URL requested by the app, in order.</summary>
    public List<string> RequestedUrls { get; } = [];

    /// <summary>Optional custom bytes per absolute URL; any other posters.test URL serves <see cref="JpegBytes"/>.</summary>
    public Dictionary<string, byte[]> Bodies { get; } = new(StringComparer.OrdinalIgnoreCase);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is null || request.RequestUri.Host != "posters.test")
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        byte[]? body;
        lock (_gate)
        {
            RequestedUrls.Add(request.RequestUri.AbsoluteUri);
            Bodies.TryGetValue(request.RequestUri.AbsoluteUri, out body);
        }

        var content = new ByteArrayContent(body ?? JpegBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private static byte[] CreateJpeg()
    {
        var bytes = new byte[96];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;
        bytes[3] = 0xE0;
        for (var i = 4; i < bytes.Length - 2; i++)
        {
            bytes[i] = (byte)(i % 251);
        }

        bytes[^2] = 0xFF;
        bytes[^1] = 0xD9;
        return bytes;
    }
}

internal static class SampleNfo
{
    public const string ExistingFilm = """
        <?xml version="1.0" encoding="utf-8" standalone="yes"?>
        <movie>
          <plot>An existing plot from another tool.</plot>
          <title>Existing Film</title>
          <rating>7.4</rating>
          <year>2024</year>
          <mpaa>PG-13</mpaa>
          <imdbid>tt2000002</imdbid>
          <runtime>112</runtime>
          <genre>Drama</genre>
          <genre>Mystery</genre>
          <director>Old Director</director>
        </movie>
        """;
}
