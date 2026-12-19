using System.Text.RegularExpressions;
using MovieListing.Core.Models;

namespace MovieListing.Core.Utilities;

/// <summary>
/// Detects Sinhala films and builds the bilingual "English - Sinhala" display title.
/// </summary>
public static partial class MovieTitleFormatter
{
    public static bool ContainsSinhala(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch is >= '\u0D80' and <= '\u0DFF')
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSinhalaLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return false;
        }

        return language
            .Split([',', ';', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(part => part.Equals("Sinhala", StringComparison.OrdinalIgnoreCase) ||
                         part.Equals("Sinhalese", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Extracts the Sinhala-script part of a folder or video name, e.g.
    /// "Visal Adare  - විසල් ආදරේ (2024)" becomes "විසල් ආදරේ".
    /// </summary>
    public static string? ExtractSinhalaTitle(string? folderName, string? videoFileName = null)
    {
        var fromFolder = ExtractSinhalaRun(folderName);
        if (fromFolder is not null)
        {
            return fromFolder;
        }

        return videoFileName is null
            ? null
            : ExtractSinhalaRun(Path.GetFileNameWithoutExtension(videoFileName));
    }

    public static bool IsSinhala(Movie movie)
    {
        if (!string.IsNullOrWhiteSpace(movie.Language))
        {
            return IsSinhalaLanguage(movie.Language);
        }

        // Before OMDb metadata is available, a Sinhala-script folder or file name is the best signal.
        return ContainsSinhala(movie.Title) ||
               ContainsSinhala(movie.OriginalTitle) ||
               ContainsSinhala(movie.FolderName) ||
               ContainsSinhala(movie.VideoFileName);
    }

    public static string? GetSinhalaTitle(Movie movie)
    {
        if (movie.OriginalTitle is { } originalTitle && ContainsSinhala(originalTitle))
        {
            return Normalize(originalTitle);
        }

        return ExtractSinhalaTitle(movie.FolderName, movie.VideoFileName)
            ?? (ContainsSinhala(movie.Title) ? Normalize(movie.Title) : null);
    }

    /// <summary>
    /// Returns "&lt;English&gt; - &lt;Sinhala&gt;" for Sinhala films that have a Sinhala title,
    /// otherwise the regular title.
    /// </summary>
    public static string Format(Movie movie)
    {
        var title = movie.Title?.Trim() ?? string.Empty;
        if (!IsSinhala(movie))
        {
            return title;
        }

        var sinhala = GetSinhalaTitle(movie);
        if (string.IsNullOrWhiteSpace(sinhala))
        {
            return title;
        }

        if (title.Length == 0)
        {
            return sinhala;
        }

        if (ContainsSinhala(title) || title.Equals(sinhala, StringComparison.OrdinalIgnoreCase))
        {
            return title;
        }

        return $"{title} - {sinhala}";
    }

    /// <summary>
    /// True when the detail page should still show the original title on its own line,
    /// i.e. when it was not already appended to the display title.
    /// </summary>
    public static bool ShowsOriginalTitleSeparately(Movie movie)
    {
        var original = movie.OriginalTitle?.Trim();
        if (string.IsNullOrWhiteSpace(original))
        {
            return false;
        }

        var title = movie.Title?.Trim() ?? string.Empty;
        if (original.Equals(title, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !(IsSinhala(movie) && original.Equals(GetSinhalaTitle(movie), StringComparison.OrdinalIgnoreCase));
    }

    private static string? ExtractSinhalaRun(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = SinhalaRunRegex().Match(text);
        return match.Success ? Normalize(match.Value) : null;
    }

    private static string Normalize(string value) =>
        WhitespaceRegex().Replace(value.Trim(), " ");

    [GeneratedRegex(@"[\u0D80-\u0DFF\u200C\u200D]+(?:\s+[\u0D80-\u0DFF\u200C\u200D]+)*")]
    private static partial Regex SinhalaRunRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
