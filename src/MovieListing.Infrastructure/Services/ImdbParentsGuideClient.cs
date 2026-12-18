using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieListing.Core.Models;
using MovieListing.Core.Services;

namespace MovieListing.Infrastructure.Services;

/// <summary>Reads IMDb Parents Guide severity levels from IMDb's public GraphQL endpoint.</summary>
public sealed partial class ImdbParentsGuideClient(HttpClient http) : IImdbParentsGuideClient
{
    private const string GraphQlEndpoint = "https://api.graphql.imdb.com/";

    public async Task<ParentsGuideRatings?> GetAsync(string imdbId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imdbId) || !ImdbIdRegex().IsMatch(imdbId.Trim()))
        {
            return null;
        }

        var id = imdbId.Trim();
        var query =
            $$"""
            query { title(id: "{{id}}") { parentsGuide { categories { category { text } severity { text } } } } }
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
            return ImdbParentsGuideParser.Parse(json);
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

public static class ImdbParentsGuideParser
{
    public static ParentsGuideRatings? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return Parse(document.RootElement);
    }

    public static ParentsGuideRatings? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("title", out var title) ||
            title.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!title.TryGetProperty("parentsGuide", out var guide) || guide.ValueKind != JsonValueKind.Object ||
            !guide.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Array)
        {
            return new ParentsGuideRatings(ContentSeverity.Unknown, ContentSeverity.Unknown);
        }

        var sexNudity = ContentSeverity.Unknown;
        var violence = ContentSeverity.Unknown;

        foreach (var item in categories.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var category = item.TryGetProperty("category", out var categoryElement) &&
                           categoryElement.ValueKind == JsonValueKind.Object &&
                           categoryElement.TryGetProperty("text", out var categoryText) &&
                           categoryText.ValueKind == JsonValueKind.String
                ? categoryText.GetString() ?? string.Empty
                : string.Empty;

            var severity = ParseSeverity(item);

            if (category.Contains("Sex", StringComparison.OrdinalIgnoreCase) &&
                category.Contains("Nudity", StringComparison.OrdinalIgnoreCase))
            {
                sexNudity = severity;
            }
            else if (category.Contains("Violence", StringComparison.OrdinalIgnoreCase))
            {
                violence = severity;
            }
        }

        return new ParentsGuideRatings(sexNudity, violence);
    }

    private static ContentSeverity ParseSeverity(JsonElement item)
    {
        if (!item.TryGetProperty("severity", out var severityElement) ||
            severityElement.ValueKind != JsonValueKind.Object ||
            !severityElement.TryGetProperty("text", out var textElement) ||
            textElement.ValueKind != JsonValueKind.String)
        {
            return ContentSeverity.Unknown;
        }

        var text = textElement.GetString();
        return Enum.TryParse<ContentSeverity>(text, ignoreCase: true, out var severity) &&
               Enum.IsDefined(severity) &&
               severity != ContentSeverity.Unknown
            ? severity
            : ContentSeverity.Unknown;
    }
}
