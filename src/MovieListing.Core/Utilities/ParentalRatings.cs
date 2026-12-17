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

    public static string ToDescription(this ParentalRating rating) => rating switch
    {
        ParentalRating.G => "General Audiences — all ages admitted.",
        ParentalRating.PG => "Parental Guidance Suggested — some material may not be suitable for children.",
        ParentalRating.PG13 => "Parents Strongly Cautioned — some material may be inappropriate for children under 13.",
        ParentalRating.R => "Restricted — under 17 requires an accompanying parent or adult guardian.",
        ParentalRating.NC17 => "Adults Only — no one 17 and under admitted.",
        ParentalRating.TVY => "All Children — appropriate for children of all ages.",
        ParentalRating.TVY7 => "Directed to Older Children — suitable for children age 7 and older.",
        ParentalRating.TVG => "General Audience — suitable for all ages.",
        ParentalRating.TVPG => "Parental Guidance Suggested — may be unsuitable for younger children.",
        ParentalRating.TV14 => "Parents Strongly Cautioned — may be unsuitable for children under 14.",
        ParentalRating.TVMA => "Mature Audience Only — designed for adults and may be unsuitable for children under 17.",
        ParentalRating.Unrated => "Not rated — no US rating is listed for this film.",
        _ => "Unknown — OMDb has no rating for this title."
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
