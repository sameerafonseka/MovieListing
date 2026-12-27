using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;

namespace MovieListing.Infrastructure.Services;

public enum TmdbErrorKind
{
    InvalidCredential,
    RateLimited,
    NotFound,
    Network,
    InvalidResponse
}

public sealed class TmdbException(TmdbErrorKind kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public TmdbErrorKind Kind { get; } = kind;
}

/// <summary>Typed HTTP client for TMDB v3. Accepts either a v3 API key or a v4 read access token.</summary>
public sealed class TmdbClient(HttpClient http) : ITmdbClient
{
    private const string ImageBaseUrl = "https://image.tmdb.org/t/p/w500";

    public async Task<IReadOnlyList<TmdbSearchItem>> SearchAsync(string credential, string title, int? year, CancellationToken ct = default)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("query", title.Trim()),
            new("include_adult", "true"),
            new("language", "en-US"),
            new("page", "1")
        };
        if (year is { } y && y > 1800)
        {
            query.Add(new("year", y.ToString(CultureInfo.InvariantCulture)));
        }

        using var document = await GetJsonAsync(credential, "search/movie", query, ct).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<TmdbSearchItem>();
        foreach (var item in results.EnumerateArray())
        {
            var id = GetId(item, "id");
            var resultTitle = GetString(item, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(resultTitle))
            {
                continue;
            }

            var originalTitle = GetString(item, "original_title");
            items.Add(new TmdbSearchItem(
                id,
                resultTitle,
                string.IsNullOrWhiteSpace(originalTitle) || originalTitle.Equals(resultTitle, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : originalTitle,
                ParseYear(GetString(item, "release_date")),
                BuildPosterUrl(GetString(item, "poster_path"))));
        }

        return items;
    }

    public async Task<TmdbMovie> GetByTmdbIdAsync(string credential, string tmdbId, CancellationToken ct = default)
    {
        var id = tmdbId.Trim();
        if (id.Length == 0 || !id.All(char.IsAsciiDigit))
        {
            throw new TmdbException(TmdbErrorKind.NotFound, "That isn't a valid TMDB movie ID.");
        }

        var query = new List<KeyValuePair<string, string>>
        {
            new("language", "en-US"),
            new("append_to_response", "credits,external_ids,release_dates,videos")
        };

        using var document = await GetJsonAsync(credential, $"movie/{id}", query, ct).ConfigureAwait(false);
        var root = document.RootElement;
        var title = GetString(root, "title");
        var detailId = GetId(root, "id") ?? id;
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new TmdbException(TmdbErrorKind.InvalidResponse, "TMDB returned an incomplete movie record.");
        }

        var credits = ParseCredits(root);
        var director = JoinCredits(credits, CreditRole.Director);
        var writers = JoinCredits(credits, CreditRole.Writer);
        var actors = JoinTopActors(credits, 12);
        var ratedRaw = ParseUsCertification(root);
        var runtime = ParseInt(root, "runtime");

        return new TmdbMovie
        {
            TmdbId = detailId,
            Title = title,
            OriginalTitle = CleanValue(GetString(root, "original_title")),
            Released = ParseDate(GetString(root, "release_date")),
            RuntimeMinutes = runtime is > 0 ? runtime : null,
            RatedRaw = ratedRaw,
            ParentalRating = ParentalRatings.Normalize(ratedRaw),
            Genres = ParseNames(root, "genres"),
            Director = CleanValue(director),
            Writers = CleanValue(writers),
            Actors = CleanValue(actors),
            Plot = CleanValue(GetString(root, "overview")),
            Tagline = CleanValue(GetString(root, "tagline")),
            Language = ParseLanguages(root),
            Country = JoinNames(root, "production_countries"),
            PosterUrl = BuildPosterUrl(GetString(root, "poster_path")),
            ImdbId = ParseImdbId(root),
            TrailerUrl = ParseTrailerUrl(root),
            VoteAverage = ParseDouble(root, "vote_average"),
            VoteCount = ParseInt(root, "vote_count"),
            Credits = credits
        };
    }

    public async Task<string?> FindMovieIdByImdbIdAsync(string credential, string imdbId, CancellationToken ct = default)
    {
        var id = imdbId?.Trim() ?? string.Empty;
        if (!ImdbReference.IsValidImdbId(id))
        {
            return null;
        }

        var query = new List<KeyValuePair<string, string>>
        {
            new("external_source", "imdb_id"),
            new("language", "en-US")
        };

        using var document = await GetJsonAsync(credential, $"find/{Uri.EscapeDataString(id)}", query, ct).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("movie_results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in results.EnumerateArray())
        {
            var tmdbId = GetId(item, "id");
            if (!string.IsNullOrWhiteSpace(tmdbId))
            {
                return tmdbId;
            }
        }

        return null;
    }

    public async Task<string?> GetTrailerUrlAsync(string credential, string tmdbId, CancellationToken ct = default)
    {
        var id = tmdbId?.Trim() ?? string.Empty;
        if (id.Length == 0 || !id.All(char.IsAsciiDigit))
        {
            return null;
        }

        using var document = await GetJsonAsync(
            credential,
            $"movie/{id}/videos",
            [new KeyValuePair<string, string>("language", "en-US")],
            ct).ConfigureAwait(false);
        return document.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
            ? PickYouTubeTrailer(results)
            : null;
    }

    public async Task<TmdbTestResult> TestCredentialAsync(string credential, CancellationToken ct = default)
    {
        try
        {
            using var _ = await GetJsonAsync(
                credential,
                "movie/550",
                [new KeyValuePair<string, string>("language", "en-US")],
                ct).ConfigureAwait(false);
            return new TmdbTestResult(true, "TMDB accepted the key.");
        }
        catch (TmdbException ex)
        {
            return new TmdbTestResult(false, ex.Message);
        }
    }

    private async Task<JsonDocument> GetJsonAsync(
        string credential,
        string path,
        IEnumerable<KeyValuePair<string, string>> query,
        CancellationToken ct)
    {
        var token = credential?.Trim() ?? string.Empty;
        if (token.Length == 0)
        {
            throw new TmdbException(TmdbErrorKind.InvalidCredential, "Add a TMDB API key or read access token in Settings.");
        }

        var parameters = query.ToList();
        var useBearer = token.StartsWith("eyJ", StringComparison.Ordinal) || token.Count(c => c == '.') == 2;
        if (!useBearer)
        {
            parameters.Insert(0, new KeyValuePair<string, string>("api_key", token));
        }

        var queryString = string.Join("&", parameters.Select(p =>
            $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        var baseUri = http.BaseAddress ?? new Uri("https://api.themoviedb.org/3/");
        var uri = new Uri(baseUri, path.TrimStart('/') + (queryString.Length > 0 ? "?" + queryString : string.Empty));

        Exception? lastError = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            HttpResponseMessage? response = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (useBearer)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }

                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = new TmdbException(TmdbErrorKind.Network, "TMDB did not respond in time. Check your connection and try again.");
            }
            catch (HttpRequestException ex)
            {
                lastError = new TmdbException(TmdbErrorKind.Network, "Could not reach TMDB. Check your connection and try again.", ex);
            }

            if (response is null)
            {
                if (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct).ConfigureAwait(false);
                    continue;
                }

                throw lastError ?? new TmdbException(TmdbErrorKind.Network, "Could not reach TMDB.");
            }

            using (response)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    throw new TmdbException(TmdbErrorKind.InvalidCredential, "TMDB rejected the API key. Update it in Settings.");
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new TmdbException(TmdbErrorKind.NotFound, "TMDB has no match for that title.");
                }

                if ((int)response.StatusCode == 429 || ((int)response.StatusCode >= 500 && (int)response.StatusCode <= 599))
                {
                    lastError = new TmdbException(
                        (int)response.StatusCode == 429 ? TmdbErrorKind.RateLimited : TmdbErrorKind.Network,
                        (int)response.StatusCode == 429
                            ? "TMDB's request limit was reached. Try again later."
                            : "TMDB is having trouble right now. Try again in a moment.");
                    if (attempt < 3)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct).ConfigureAwait(false);
                        continue;
                    }

                    throw lastError;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new TmdbException(TmdbErrorKind.Network, $"TMDB returned HTTP {(int)response.StatusCode}.");
                }

                try
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        document.Dispose();
                        throw new TmdbException(TmdbErrorKind.InvalidResponse, "TMDB returned an unexpected response.");
                    }

                    return document;
                }
                catch (JsonException ex)
                {
                    throw new TmdbException(TmdbErrorKind.InvalidResponse, "TMDB returned a response that could not be read.", ex);
                }
            }
        }

        throw lastError ?? new TmdbException(TmdbErrorKind.Network, "Could not reach TMDB.");
    }

    /// <summary>
    /// Reads the full cast in billing order (with characters) and maps the key crew jobs from the
    /// credits block. Names are deduplicated per role, with a person's writer jobs joined.
    /// </summary>
    private static IReadOnlyList<PersonCredit> ParseCredits(JsonElement root)
    {
        var credits = new List<PersonCredit>();
        if (!root.TryGetProperty("credits", out var block) || block.ValueKind != JsonValueKind.Object)
        {
            return credits;
        }

        if (block.TryGetProperty("crew", out var crew) && crew.ValueKind == JsonValueKind.Array)
        {
            foreach (var member in crew.EnumerateArray())
            {
                var name = GetString(member, "name");
                var job = GetString(member, "job");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(job) || MapCrewRole(job) is not { } role)
                {
                    continue;
                }

                PersonNames.Merge(credits, new PersonCredit(name, role, Job: job.Trim()));
            }
        }

        if (block.TryGetProperty("cast", out var cast) && cast.ValueKind == JsonValueKind.Array)
        {
            var position = 0;
            foreach (var member in cast.EnumerateArray())
            {
                var name = GetString(member, "name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    PersonNames.Merge(credits, new PersonCredit(
                        name,
                        CreditRole.Actor,
                        Character: GetString(member, "character"),
                        Order: ParseInt(member, "order") ?? position));
                }

                position++;
            }
        }

        return credits;
    }

    private static CreditRole? MapCrewRole(string job) => job.Trim().ToLowerInvariant() switch
    {
        "director" => CreditRole.Director,
        "screenplay" or "writer" or "story" or "teleplay" or "screenstory" => CreditRole.Writer,
        "producer" or "executive producer" or "co-producer" or "associate producer" or "line producer" => CreditRole.Producer,
        "original music composer" or "music" or "composer" => CreditRole.Composer,
        "director of photography" => CreditRole.Cinematographer,
        "editor" or "film editor" => CreditRole.Editor,
        _ => null
    };

    private static string? JoinCredits(IReadOnlyList<PersonCredit> credits, CreditRole role)
    {
        var names = new List<string>();
        foreach (var credit in credits)
        {
            if (credit.Role == role)
            {
                AddDistinct(names, credit.Name);
            }
        }

        return JoinDistinct(names);
    }

    private static string? JoinTopActors(IReadOnlyList<PersonCredit> credits, int max)
    {
        var names = new List<string>();
        foreach (var credit in credits.Where(c => c.Role == CreditRole.Actor).OrderBy(c => c.Order ?? int.MaxValue))
        {
            AddDistinct(names, credit.Name);
            if (names.Count >= max)
            {
                break;
            }
        }

        return JoinDistinct(names);
    }

    private static string? ParseUsCertification(JsonElement root)
    {
        if (!root.TryGetProperty("release_dates", out var releaseDates) ||
            !releaseDates.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var country in results.EnumerateArray())
        {
            if (GetString(country, "iso_3166_1") is not { } code ||
                !code.Equals("US", StringComparison.OrdinalIgnoreCase) ||
                !country.TryGetProperty("release_dates", out var entries) ||
                entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var entry in entries.EnumerateArray())
            {
                var certification = GetString(entry, "certification");
                if (!string.IsNullOrWhiteSpace(certification))
                {
                    return certification.Trim();
                }
            }
        }

        return null;
    }

    private static IReadOnlyList<string> ParseNames(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var names = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            var name = GetString(item, "name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                AddDistinct(names, name);
            }
        }

        return names;
    }

    private static string? JoinNames(JsonElement root, string property)
    {
        var names = ParseNames(root, property);
        return names.Count == 0 ? null : string.Join(", ", names);
    }

    private static string? ParseLanguages(JsonElement root)
    {
        if (root.TryGetProperty("spoken_languages", out var languages) && languages.ValueKind == JsonValueKind.Array)
        {
            var names = new List<string>();
            foreach (var language in languages.EnumerateArray())
            {
                var name = GetString(language, "english_name") ?? GetString(language, "name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    AddDistinct(names, name);
                }
            }

            if (names.Count > 0)
            {
                return string.Join(", ", names);
            }
        }

        var code = GetString(root, "original_language");
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        return code.ToLowerInvariant() switch
        {
            "si" => "Sinhala",
            "en" => "English",
            "ta" => "Tamil",
            "hi" => "Hindi",
            "te" => "Telugu",
            "ml" => "Malayalam",
            "bn" => "Bengali",
            "ur" => "Urdu",
            "fr" => "French",
            "es" => "Spanish",
            "de" => "German",
            "it" => "Italian",
            "ja" => "Japanese",
            "ko" => "Korean",
            "zh" => "Chinese",
            "ru" => "Russian",
            _ => code
        };
    }

    private static string? ParseImdbId(JsonElement root)
    {
        if (!root.TryGetProperty("external_ids", out var externalIds) || externalIds.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var imdbId = GetString(externalIds, "imdb_id");
        return ImdbReference.IsValidImdbId(imdbId) ? imdbId : null;
    }

    private static string? ParseTrailerUrl(JsonElement root)
    {
        if (!root.TryGetProperty("videos", out var videos) || videos.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return videos.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
            ? PickYouTubeTrailer(results)
            : null;
    }

    /// <summary>
    /// Chooses the best YouTube trailer from a TMDB videos results array: official trailer first,
    /// then any trailer, then teaser/clip; English is preferred within the same kind.
    /// </summary>
    private static string? PickYouTubeTrailer(JsonElement results)
    {
        string? bestKey = null;
        var bestScore = int.MaxValue;
        foreach (var video in results.EnumerateArray())
        {
            if (!string.Equals(GetString(video, "site"), "YouTube", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var key = GetString(video, "key");
            if (!TrailerReference.IsValidYouTubeKey(key))
            {
                continue;
            }

            var type = GetString(video, "type") ?? string.Empty;
            var typeRank = type.Equals("Trailer", StringComparison.OrdinalIgnoreCase) ? 0
                : type.Equals("Teaser", StringComparison.OrdinalIgnoreCase) ? 1
                : type.Equals("Clip", StringComparison.OrdinalIgnoreCase) ? 2
                : -1;
            if (typeRank < 0)
            {
                continue;
            }

            var officialRank = video.TryGetProperty("official", out var official) && official.ValueKind == JsonValueKind.True ? 0 : 1;
            var language = GetString(video, "iso_639_1") ?? string.Empty;
            var languageRank = language.Equals("en", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            var score = typeRank * 100 + officialRank * 10 + languageRank;
            if (score < bestScore)
            {
                bestScore = score;
                bestKey = key!.Trim();
            }
        }

        return bestKey is null ? null : TrailerReference.GetWatchUrl(bestKey);
    }

    private static string? BuildPosterUrl(string? posterPath)
    {
        if (string.IsNullOrWhiteSpace(posterPath))
        {
            return null;
        }

        var path = posterPath.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            return absolute.AbsoluteUri;
        }

        return ImageBaseUrl + (path.StartsWith('/') ? path : "/" + path);
    }

    private static string? GetId(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!.Trim(),
            _ => null
        };
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };

        return string.IsNullOrWhiteSpace(text) || text.Equals("N/A", StringComparison.OrdinalIgnoreCase) ? null : text.Trim();
    }

    private static string? CleanValue(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void AddDistinct(List<string> values, string value)
    {
        if (!values.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            values.Add(value);
        }
    }

    private static string? JoinDistinct(List<string> values) => values.Count == 0 ? null : string.Join(", ", values);

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private static int? ParseYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 4 || !int.TryParse(value.AsSpan(0, 4), out var year))
        {
            return null;
        }

        return year is >= 1870 and <= 2200 ? year : null;
    }

    private static int? ParseInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => null
        };
    }

    private static double? ParseDouble(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) && number > 0 => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0 => number,
            _ => null
        };
    }
}
