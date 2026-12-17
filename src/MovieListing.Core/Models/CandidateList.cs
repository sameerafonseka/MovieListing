using System.Text.Json;

namespace MovieListing.Core.Models;

/// <summary>Serialization helper for the small candidate list kept while a movie needs a manual match.</summary>
public static class CandidateList
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(IEnumerable<MovieCandidate> candidates) =>
        JsonSerializer.Serialize(candidates.Take(10).ToList(), Options);

    public static IReadOnlyList<MovieCandidate> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<MovieCandidate>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
