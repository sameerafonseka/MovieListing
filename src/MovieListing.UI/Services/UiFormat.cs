using System.Globalization;
using MovieListing.Core.Models;
using MovieListing.Core.Services;

namespace MovieListing.UI.Services;

public static class UiFormat
{
    public static string Runtime(int? minutes)
    {
        if (minutes is null or <= 0)
        {
            return "Runtime unknown";
        }

        var value = minutes.Value;
        return value >= 60 ? $"{value / 60}h {(value % 60):00}m" : $"{value}m";
    }

    public static string ShortRuntime(int? minutes)
    {
        if (minutes is null or <= 0)
        {
            return string.Empty;
        }

        var value = minutes.Value;
        return value >= 60 ? $"{value / 60}h {(value % 60):00}m" : $"{value}m";
    }

    public static string Rating(double? rating) =>
        rating is null ? "–" : rating.Value.ToString("0.0", CultureInfo.InvariantCulture);

    public static string Votes(int? votes)
    {
        if (votes is null or <= 0)
        {
            return string.Empty;
        }

        var value = votes.Value;
        if (value >= 1_000_000)
        {
            return $"{value / 1_000_000d:0.#}M votes";
        }

        if (value >= 1_000)
        {
            return $"{value / 1_000d:0.#}K votes";
        }

        return $"{value} votes";
    }

    public static string FileSize(long bytes)
    {
        if (bytes <= 0) return "Unknown size";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    public static string Date(DateTime? utc, string fallback = "Not yet")
    {
        if (utc is null) return fallback;
        return utc.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }

    public static string StatusLabel(MetadataState state) => state switch
    {
        MetadataState.Matched => "Details saved",
        MetadataState.NeedsReview => "Needs a match",
        MetadataState.Failed => "Couldn't fetch",
        MetadataState.Conflict => "Needs a file decision",
        _ => "Details not fetched"
    };

    public static string PosterUrl(IPosterUrlProvider provider, Movie movie)
    {
        if (string.IsNullOrWhiteSpace(movie.PosterFileName))
        {
            return string.Empty;
        }

        return provider.GetPosterUrl(movie.Id, movie.PosterFileName, movie.MetadataFetchedUtc);
    }

    public static int TitleHue(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return 190;
        unchecked
        {
            uint hash = 2166136261;
            foreach (var ch in title)
            {
                hash ^= char.ToUpperInvariant(ch);
                hash *= 16777619;
            }

            return (int)(hash % 360);
        }
    }

    /// <summary>Short role label used in chips, card badges and summaries.</summary>
    public static string RoleName(CreditRole role) => role switch
    {
        CreditRole.Director => "Director",
        CreditRole.Writer => "Writer",
        CreditRole.Actor => "Cast",
        CreditRole.Producer => "Producer",
        CreditRole.Composer => "Composer",
        CreditRole.Cinematographer => "Cinematographer",
        CreditRole.Editor => "Editor",
        _ => role.ToString()
    };

    /// <summary>Heading for a role group in a film's cast &amp; crew list.</summary>
    public static string RoleHeading(CreditRole role) => role switch
    {
        CreditRole.Director => "Director",
        CreditRole.Writer => "Writers",
        CreditRole.Actor => "Cast",
        CreditRole.Producer => "Producers",
        CreditRole.Composer => "Composer",
        CreditRole.Cinematographer => "Cinematography",
        CreditRole.Editor => "Editor",
        _ => role.ToString()
    };

    /// <summary>For example "Director, Writer · 6 films" for a person result.</summary>
    public static string PersonMeta(PersonSummary person) =>
        person.Roles.Count == 0
            ? FilmCount(person.MovieCount)
            : $"{string.Join(", ", person.Roles.Select(RoleName))} · {FilmCount(person.MovieCount)}";

    public static string FilmCount(int count) => count == 1 ? "1 film" : $"{count} films";

    public static string Initials(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "?";
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1) return words[0][..1].ToUpperInvariant();
        return string.Concat(words[0][..1], words[1][..1]).ToUpperInvariant();
    }
}
