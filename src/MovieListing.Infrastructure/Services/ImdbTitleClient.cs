using System.Globalization;
using System.Text;
using System.Text.Json;
using MovieListing.Core.Models;
using MovieListing.Core.Utilities;

namespace MovieListing.Infrastructure.Services;

public interface IImdbTitleClient
{
    Task<ImdbTitle?> GetTitleAsync(string imdbId, CancellationToken ct = default);
}

/// <summary>Reads title details from IMDb's public GraphQL endpoint, used when OMDb has no record for an IMDb ID.</summary>
public sealed class ImdbTitleClient(HttpClient http) : IImdbTitleClient
{
    private const string GraphQlEndpoint = "https://api.graphql.imdb.com/";

    public async Task<ImdbTitle?> GetTitleAsync(string imdbId, CancellationToken ct = default)
    {
        var id = imdbId?.Trim() ?? string.Empty;
        if (!ImdbReference.IsValidImdbId(id))
        {
            return null;
        }

        id = "tt" + id[2..];
        var query =
            $$"""
            query { title(id: "{{id}}") { id titleText { text } originalTitleText { text } releaseYear { year } runtime { seconds } genres { genres { text } } ratingsSummary { aggregateRating voteCount } primaryImage { url } countriesOfOrigin { countries { text } } spokenLanguages { spokenLanguages { text } } principalCredits { category { text } credits { name { nameText { text } } } } } }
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
            return ImdbTitleParser.Parse(json);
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
}

public static class ImdbTitleParser
{
    private const int MaxNames = 12;

    public static ImdbTitle? Parse(string json)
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

        var imdbId = GetString(title, "id")?.Trim();
        var name = GetTextObject(title, "titleText")?.Trim();
        if (!ImdbReference.IsValidImdbId(imdbId) || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var originalTitle = GetTextObject(title, "originalTitleText")?.Trim();
        var (director, writers, actors) = ParsePrincipalCredits(title);

        return new ImdbTitle
        {
            ImdbId = imdbId!,
            Title = name,
            OriginalTitle = string.IsNullOrWhiteSpace(originalTitle) || originalTitle.Equals(name, StringComparison.OrdinalIgnoreCase)
                ? null
                : originalTitle,
            Year = ParseYear(title),
            RuntimeMinutes = ParseRuntimeMinutes(title),
            PosterUrl = ParsePosterUrl(title),
            Genres = ParseGenres(title),
            Director = director,
            Writers = writers,
            Actors = actors,
            Language = ParseJoinTexts(title, "spokenLanguages", "spokenLanguages"),
            Country = ParseJoinTexts(title, "countriesOfOrigin", "countries"),
            Rating = ParseRating(title),
            Votes = ParseVotes(title)
        };
    }

    private static int? ParseYear(JsonElement title)
    {
        if (!title.TryGetProperty("releaseYear", out var releaseYear) || releaseYear.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var year = ParseInt(releaseYear, "year");
        return year is >= 1870 and <= 2200 ? year : null;
    }

    private static int? ParseRuntimeMinutes(JsonElement title)
    {
        if (!title.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var seconds = ParseInt(runtime, "seconds");
        return seconds is > 0 ? Math.Max(1, (int)Math.Round(seconds.Value / 60.0, MidpointRounding.AwayFromZero)) : null;
    }

    private static string? ParsePosterUrl(JsonElement title)
    {
        if (!title.TryGetProperty("primaryImage", out var image) || image.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var url = GetString(image, "url")?.Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? url
            : null;
    }

    private static IReadOnlyList<string> ParseGenres(JsonElement title)
    {
        var genres = new List<string>();
        if (!title.TryGetProperty("genres", out var genresObject) || genresObject.ValueKind != JsonValueKind.Object ||
            !genresObject.TryGetProperty("genres", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return genres;
        }

        foreach (var item in array.EnumerateArray())
        {
            AddDistinct(genres, GetString(item, "text"));
        }

        return genres;
    }

    private static string? ParseJoinTexts(JsonElement title, string property, string arrayProperty)
    {
        var values = new List<string>();
        if (!title.TryGetProperty(property, out var container) || container.ValueKind != JsonValueKind.Object ||
            !container.TryGetProperty(arrayProperty, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in array.EnumerateArray())
        {
            AddDistinct(values, GetString(item, "text"));
        }

        return JoinOrNull(values);
    }

    private static (string? Director, string? Writers, string? Actors) ParsePrincipalCredits(JsonElement title)
    {
        if (!title.TryGetProperty("principalCredits", out var credits) || credits.ValueKind != JsonValueKind.Array)
        {
            return (null, null, null);
        }

        var directors = new List<string>();
        var writers = new List<string>();
        var actors = new List<string>();
        foreach (var group in credits.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object ||
                !group.TryGetProperty("category", out var category) || category.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var categoryText = GetString(category, "text") ?? string.Empty;
            List<string>? target = categoryText.StartsWith("Director", StringComparison.OrdinalIgnoreCase)
                ? directors
                : categoryText.StartsWith("Writer", StringComparison.OrdinalIgnoreCase)
                    ? writers
                    : categoryText.Equals("Stars", StringComparison.OrdinalIgnoreCase) ||
                      categoryText.Equals("Cast", StringComparison.OrdinalIgnoreCase)
                        ? actors
                        : null;
            if (target is null || !group.TryGetProperty("credits", out var groupCredits) || groupCredits.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var credit in groupCredits.EnumerateArray())
            {
                if (target.Count >= MaxNames)
                {
                    break;
                }

                if (credit.ValueKind != JsonValueKind.Object ||
                    !credit.TryGetProperty("name", out var person) || person.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                AddDistinct(target, GetTextObject(person, "nameText"));
            }
        }

        return (JoinOrNull(directors), JoinOrNull(writers), JoinOrNull(actors));
    }

    private static double? ParseRating(JsonElement title)
    {
        if (!title.TryGetProperty("ratingsSummary", out var summary) || summary.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var rating = ParseDouble(summary, "aggregateRating");
        return rating is > 0 ? rating : null;
    }

    private static int? ParseVotes(JsonElement title)
    {
        if (!title.TryGetProperty("ratingsSummary", out var summary) || summary.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var votes = ParseInt(summary, "voteCount");
        return votes is > 0 ? votes : null;
    }

    private static string? GetTextObject(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return GetString(value, "text")?.Trim();
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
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
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
            _ => null
        };
    }

    private static void AddDistinct(List<string> values, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var trimmed = value.Trim();
        if (values.Count < MaxNames && !values.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
        {
            values.Add(trimmed);
        }
    }

    private static string? JoinOrNull(List<string> values) =>
        values.Count == 0 ? null : string.Join(", ", values);
}
