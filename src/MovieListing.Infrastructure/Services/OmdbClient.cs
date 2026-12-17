using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;

namespace MovieListing.Infrastructure.Services;

public enum OmdbErrorKind
{
    InvalidApiKey,
    RateLimited,
    NotFound,
    TooManyResults,
    Network,
    InvalidResponse
}

public sealed class OmdbException(OmdbErrorKind kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public OmdbErrorKind Kind { get; } = kind;
}

/// <summary>Typed HTTP client for the OMDb API. The API key is only ever sent from the server process.</summary>
public sealed class OmdbClient : IOmdbClient
{
    private static readonly SemaphoreSlim RequestGate = new(2, 2);
    private readonly HttpClient _http;
    private readonly MovieListingOptions _options;

    public OmdbClient(HttpClient http, MovieListingOptions options)
    {
        _http = http;
        _options = options;
    }

    public async Task<IReadOnlyList<OmdbSearchItem>> SearchAsync(string apiKey, string title, int? year, CancellationToken ct = default)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("s", title.Trim()),
            new("type", "movie")
        };
        if (year is { } y && y > 1800)
        {
            query.Add(new("y", y.ToString(CultureInfo.InvariantCulture)));
        }

        using var document = await GetJsonAsync(apiKey, query, ct).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("Search", out var search) || search.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var results = new List<OmdbSearchItem>();
        foreach (var item in search.EnumerateArray())
        {
            var id = GetString(item, "imdbID");
            var resultTitle = GetString(item, "Title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(resultTitle))
            {
                continue;
            }

            var poster = GetString(item, "Poster");
            results.Add(new OmdbSearchItem(
                resultTitle,
                ParseYear(GetString(item, "Year")),
                id,
                IsHttpUrl(poster) ? poster : null));
        }

        return results;
    }

    public async Task<OmdbMovie> GetByImdbIdAsync(string apiKey, string imdbId, CancellationToken ct = default)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("i", imdbId.Trim()),
            new("plot", "full")
        };

        using var document = await GetJsonAsync(apiKey, query, ct).ConfigureAwait(false);
        var root = document.RootElement;
        var title = GetString(root, "Title");
        var id = GetString(root, "imdbID");
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(id))
        {
            throw new OmdbException(OmdbErrorKind.InvalidResponse, "OMDb returned an incomplete movie record.");
        }

        var ratedRaw = GetString(root, "Rated");
        var releasedText = GetString(root, "Released");
        var poster = GetString(root, "Poster");

        return new OmdbMovie
        {
            ImdbId = id,
            Title = title,
            Year = GetString(root, "Year"),
            Released = ParseDate(releasedText),
            RuntimeMinutes = ParseRuntime(GetString(root, "Runtime")),
            RatedRaw = string.Equals(ratedRaw, "N/A", StringComparison.OrdinalIgnoreCase) ? null : ratedRaw,
            ParentalRating = ParentalRatings.Normalize(ratedRaw),
            Genres = SplitList(GetString(root, "Genre")),
            Director = CleanOmdbValue(GetString(root, "Director")),
            Writers = CleanOmdbValue(GetString(root, "Writer")),
            Actors = CleanOmdbValue(GetString(root, "Actors")),
            Plot = CleanOmdbValue(GetString(root, "Plot")),
            Language = CleanOmdbValue(GetString(root, "Language")),
            Country = CleanOmdbValue(GetString(root, "Country")),
            Awards = CleanOmdbValue(GetString(root, "Awards")),
            PosterUrl = IsHttpUrl(poster) ? poster : null,
            ImdbRating = ParseDouble(GetString(root, "imdbRating")),
            ImdbVotes = ParseVotes(GetString(root, "imdbVotes"))
        };
    }

    public async Task<OmdbTestResult> TestApiKeyAsync(string apiKey, CancellationToken ct = default)
    {
        try
        {
            using var _ = await GetJsonAsync(apiKey, [new("i", "tt0111161"), new("plot", "short")], ct).ConfigureAwait(false);
            return new OmdbTestResult(true, "OMDb accepted the key.");
        }
        catch (OmdbException ex)
        {
            return new OmdbTestResult(false, ex.Message);
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string apiKey, IEnumerable<KeyValuePair<string, string>> query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new OmdbException(OmdbErrorKind.InvalidApiKey, "Add an OMDb API key in Settings.");
        }

        var parameters = new List<KeyValuePair<string, string>> { new("apikey", apiKey) };
        parameters.AddRange(query);
        var queryString = string.Join("&", parameters.Select(p =>
            $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));

        var baseUrl = _options.OmdbBaseUrl.EndsWith('/') ? _options.OmdbBaseUrl : _options.OmdbBaseUrl + "/";
        var uri = new Uri(new Uri(baseUrl), "?" + queryString);

        Exception? lastNetworkError = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            HttpResponseMessage? response = null;
            try
            {
                await RequestGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                }
                finally
                {
                    RequestGate.Release();
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastNetworkError = new OmdbException(OmdbErrorKind.Network, "OMDb did not respond in time. Check your connection and try again.");
            }
            catch (HttpRequestException ex)
            {
                lastNetworkError = new OmdbException(OmdbErrorKind.Network, "Could not reach OMDb. Check your connection and try again.", ex);
            }

            if (response is null)
            {
                if (attempt < 3)
                {
                    await DelayAsync(attempt, null, ct).ConfigureAwait(false);
                    continue;
                }

                throw lastNetworkError ?? new OmdbException(OmdbErrorKind.Network, "Could not reach OMDb.");
            }

            using (response)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    throw new OmdbException(OmdbErrorKind.InvalidApiKey, "OMDb rejected the API key. Update it in Settings.");
                }

                if ((int)response.StatusCode == 429 ||
                    ((int)response.StatusCode >= 500 && (int)response.StatusCode <= 599))
                {
                    lastNetworkError = new OmdbException(
                        (int)response.StatusCode == 429 ? OmdbErrorKind.RateLimited : OmdbErrorKind.Network,
                        (int)response.StatusCode == 429
                            ? "OMDb's request limit was reached. Try again later or upgrade your OMDb plan."
                            : "OMDb is having trouble right now. Try again in a moment.");

                    if (attempt < 3)
                    {
                        await DelayAsync(attempt, response.Headers.RetryAfter, ct).ConfigureAwait(false);
                        continue;
                    }

                    throw lastNetworkError;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new OmdbException(OmdbErrorKind.Network, $"OMDb returned HTTP {(int)response.StatusCode}.");
                }

                JsonDocument document;
                try
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                }
                catch (JsonException ex)
                {
                    throw new OmdbException(OmdbErrorKind.InvalidResponse, "OMDb returned a response that could not be read.", ex);
                }

                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    document.Dispose();
                    throw new OmdbException(OmdbErrorKind.InvalidResponse, "OMDb returned an unexpected response.");
                }

                var responseFlag = GetString(document.RootElement, "Response");
                if (!string.Equals(responseFlag, "False", StringComparison.OrdinalIgnoreCase))
                {
                    return document;
                }

                var error = GetString(document.RootElement, "Error") ?? "OMDb could not complete the request.";
                document.Dispose();
                throw MapError(error);
            }
        }

        throw lastNetworkError ?? new OmdbException(OmdbErrorKind.Network, "Could not reach OMDb.");
    }

    private static OmdbException MapError(string error)
    {
        var lower = error.ToLowerInvariant();
        if (lower.Contains("invalid api key") || lower.Contains("no api key") || lower.Contains("invalid key"))
        {
            return new OmdbException(OmdbErrorKind.InvalidApiKey, "OMDb rejected the API key. Update it in Settings.");
        }

        if (lower.Contains("limit"))
        {
            return new OmdbException(OmdbErrorKind.RateLimited, "OMDb's request limit was reached. Try again later or upgrade your OMDb plan.");
        }

        if (lower.Contains("too many results"))
        {
            return new OmdbException(OmdbErrorKind.TooManyResults, "OMDb found too many possible titles. Add a year or use a more specific title.");
        }

        if (lower.Contains("not found") || lower.Contains("incorrect imdb id") || lower.Contains("error getting data"))
        {
            return new OmdbException(OmdbErrorKind.NotFound, "OMDb has no match for that title.");
        }

        return new OmdbException(OmdbErrorKind.InvalidResponse, error);
    }

    private static async Task DelayAsync(int attempt, RetryConditionHeaderValue? retryAfter, CancellationToken ct)
    {
        var delay = TimeSpan.FromMilliseconds(450 * attempt);
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            delay = delta > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delta;
        }
        else if (retryAfter?.Date is { } date)
        {
            var until = date - DateTimeOffset.UtcNow;
            if (until > TimeSpan.Zero)
            {
                delay = until > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : until;
            }
        }

        await Task.Delay(delay, ct).ConfigureAwait(false);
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

        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static string? CleanOmdbValue(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Equals("N/A", StringComparison.OrdinalIgnoreCase) ? null : value.Trim();

    private static bool IsHttpUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static IReadOnlyList<string> SplitList(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static int? ParseYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 4 || !int.TryParse(value.AsSpan(0, 4), out var year))
        {
            return null;
        }

        return year is >= 1870 and <= 2200 ? year : null;
    }

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] formats = ["dd MMM yyyy", "d MMM yyyy", "yyyy-MM-dd", "yyyy"];
        return DateOnly.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    private static int? ParseRuntime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var hours = 0;
        var minutes = 0;
        var hourIndex = value.IndexOf('h');
        if (hourIndex > 0 && int.TryParse(value[..hourIndex].Trim(), out var h))
        {
            hours = h;
        }

        var minIndex = value.IndexOf("min", StringComparison.OrdinalIgnoreCase);
        var minutePart = hourIndex > 0
            ? (minIndex > hourIndex ? value[(hourIndex + 1)..minIndex] : string.Empty)
            : (minIndex > 0 ? value[..minIndex] : value);
        if (int.TryParse(new string(minutePart.Where(char.IsDigit).ToArray()), out var m))
        {
            minutes = m;
        }

        var total = hours * 60 + minutes;
        return total > 0 ? total : null;
    }

    private static double? ParseDouble(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number
            : null;
    }

    private static int? ParseVotes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var digits = new string(value.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
    }
}
