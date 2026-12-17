using MovieListing.Core.Models;

namespace MovieListing.Core.Utilities;

public static class ParentalRatings
{
    public static ParentalRating Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ParentalRating.Unknown;
        }

        var value = raw.Trim().ToUpperInvariant().Replace('–', '-').Replace('—', '-');
        if (value.StartsWith("RATED ", StringComparison.Ordinal))
        {
            value = value[6..].Trim();
        }

        var compact = value.Replace("-", string.Empty).Replace(" ", string.Empty).Replace("_", string.Empty);
        return compact switch
        {
            "G" => ParentalRating.G,
            "PG" => ParentalRating.PG,
            "PG13" => ParentalRating.PG13,
            "R" => ParentalRating.R,
            "NC17" => ParentalRating.NC17,
            "TVY" => ParentalRating.TVY,
            "TVY7" or "TVY7FV" => ParentalRating.TVY7,
            "TVG" => ParentalRating.TVG,
            "TVPG" => ParentalRating.TVPG,
            "TV14" => ParentalRating.TV14,
            "TVMA" => ParentalRating.TVMA,
            "NOTRATED" or "UNRATED" or "NR" or "APPROVED" or "PASSED" => ParentalRating.Unrated,
            _ => ParentalRating.Unknown
        };
    }

    public static string ToDisplayName(this ParentalRating rating) => rating switch
    {
        ParentalRating.G => "G",
        ParentalRating.PG => "PG",
        ParentalRating.PG13 => "PG-13",
        ParentalRating.R => "R",
        ParentalRating.NC17 => "NC-17",
        ParentalRating.TVY => "TV-Y",
        ParentalRating.TVY7 => "TV-Y7",
        ParentalRating.TVG => "TV-G",
        ParentalRating.TVPG => "TV-PG",
        ParentalRating.TV14 => "TV-14",
        ParentalRating.TVMA => "TV-MA",
        ParentalRating.Unrated => "Not rated",
        _ => "Unrated"
    };

    public static IReadOnlyList<ParentalRating> All { get; } =
    [
        ParentalRating.G,
        ParentalRating.PG,
        ParentalRating.PG13,
        ParentalRating.R,
        ParentalRating.NC17,
        ParentalRating.TVY,
        ParentalRating.TVY7,
        ParentalRating.TVG,
        ParentalRating.TVPG,
        ParentalRating.TV14,
        ParentalRating.TVMA,
        ParentalRating.Unrated,
        ParentalRating.Unknown
    ];
}
