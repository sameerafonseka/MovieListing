using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieListing.Core.Utilities;

namespace MovieListing.Infrastructure.Services;

public sealed record ImdbTitleFacts(string? PosterUrl, double? Rating, int? Votes);

/// <summary>Reads primary poster and ratings from IMDb's public GraphQL endpoint.</summary>
public interface IImdbTitleFactsClient
{
    Task<ImdbTitleFacts?> GetAsync(string imdbId, CancellationToken ct = default);
}

public sealed partial class ImdbTitleFactsClient(HttpClient http) : IImdbTitleFactsClient
{
    private const string GraphQlEndpoint = "https://api.graphql.imdb.com/";

    public async Task<ImdbTitleFacts?> GetAsync(string imdbId, CancellationToken ct = default)
    {
        var id = imdbId?.Trim() ?? string.Empty;
        if (!ImdbReference.IsValidImdbId(id) || !ImdbIdRegex().IsMatch(id))
        {
            return null;
        }

        id = "tt" + id[2..];
        var query =
            $$"""
            query { title(id: "{{id}}") { primaryImage { url } ratingsSummary { aggregateRating voteCount } } }
            """;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, GraphQlEndpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { query }), Encoding.UTF8, "application/json")
            };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.TryAddWithoutValidation("Origin", "https://www.imdb.com");
            request.Headers.TryAddWithoutValidation("Referer", "https://www.imdb.com/");
            request.Headers.TryAddWithoutValidation("x-imdb-client-name", "imdb-web-next");

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ImdbTitleFactsParser.Parse(json);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^tt\d{5,12}$", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbIdRegex();
}

public static class ImdbTitleFactsParser
{
    public static ImdbTitleFacts? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var posterUrl = ParsePosterUrl(title);
        var (rating, votes) = ParseRatings(title);
        if (posterUrl is null && rating is null && votes is null)
        {
            return null;
        }

        return new ImdbTitleFacts(posterUrl, rating, votes);
    }

    private static string? ParsePosterUrl(JsonElement title)
    {
        if (!title.TryGetProperty("primaryImage", out var image) || image.ValueKind != JsonValueKind.Object ||
            !image.TryGetProperty("url", out var urlElement) || urlElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var url = urlElement.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? url
            : null;
    }

    private static (double? Rating, int? Votes) ParseRatings(JsonElement title)
    {
        if (!title.TryGetProperty("ratingsSummary", out var summary) || summary.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        var rating = ParseDouble(summary, "aggregateRating");
        var votes = ParseInt(summary, "voteCount");
        return (rating is > 0 ? rating : null, votes is > 0 ? votes : null);
    }

    private static double? ParseDouble(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
            _ => null
        };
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
}
