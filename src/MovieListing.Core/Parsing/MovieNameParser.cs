using System.Text.RegularExpressions;
using MovieListing.Core.Utilities;

namespace MovieListing.Core.Parsing;

public sealed record ParsedMovieName(string Title, int? Year);

/// <summary>
/// Derives a searchable title and year from a movie folder or video file name.
/// It only handles naming; it never touches files.
/// </summary>
public static partial class MovieNameParser
{
    public static ParsedMovieName Parse(string folderName, string videoFileName)
    {
        var folder = ParseFolder(folderName);
        var file = ParseFileName(videoFileName);

        // The folder name is authoritative when it carries a release year. Without a year, a more
        // descriptive video file name wins (for example "Downloads/The.Matrix.1999.1080p...").
        if (folder.Year is null &&
            !string.IsNullOrWhiteSpace(file.Title) &&
            (file.Year is not null || file.Title.Length > folder.Title.Length))
        {
            return new ParsedMovieName(file.Title, file.Year ?? folder.Year);
        }

        var title = !string.IsNullOrWhiteSpace(folder.Title)
            ? folder.Title
            : !string.IsNullOrWhiteSpace(file.Title) ? file.Title : "Untitled";

        var year = folder.Year ?? file.Year;
        return new ParsedMovieName(title, year);
    }

    public static ParsedMovieName ParseFolder(string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return new ParsedMovieName(string.Empty, null);
        }

        var withoutBrackets = BracketGroupRegex().Replace(folderName, " ").Trim();
        var yearMatch = FindLastYear(withoutBrackets);
        if (yearMatch is not null)
        {
            var before = withoutBrackets[..yearMatch.Index];
            var title = CleanTitle(before);
            if (title.Length > 0)
            {
                return new ParsedMovieName(title, yearMatch.Year);
            }
        }

        return new ParsedMovieName(CleanTitle(withoutBrackets), null);
    }

    public static ParsedMovieName ParseFileName(string videoFileName)
    {
        if (string.IsNullOrWhiteSpace(videoFileName))
        {
            return new ParsedMovieName(string.Empty, null);
        }

        var name = Path.GetFileNameWithoutExtension(videoFileName);
        name = BracketGroupRegex().Replace(name, " ").Trim();

        var yearMatch = FindLastYear(name);
        if (yearMatch is not null)
        {
            var before = name[..yearMatch.Index];
            var title = CleanTitle(before, normalizeSeparators: true);
            if (title.Length > 0)
            {
                return new ParsedMovieName(title, yearMatch.Year);
            }
        }

        var stripped = ReleaseTokenRegex().Replace(name, " ");
        stripped = TrailingGroupRegex().Replace(stripped, " ");
        return new ParsedMovieName(CleanTitle(stripped, normalizeSeparators: true), null);
    }

    private static string CleanTitle(string value, bool normalizeSeparators = false)
    {
        var text = value;
        if (normalizeSeparators)
        {
            text = text.Replace('.', ' ').Replace('_', ' ');
        }

        text = BracketGroupRegex().Replace(text, " ");
        text = StripSinhalaSegment(text);
        text = WhitespaceRegex().Replace(text, " ");
        text = text.Trim().Trim('-', '–', '—', '(', '[').Trim();
        return text;
    }

    /// <summary>
    /// Keeps the searchable English title when a folder carries both, e.g.
    /// "Visal Adare - විසල් ආදරේ" becomes the English part only. A title that is entirely
    /// Sinhala is left untouched.
    /// </summary>
    private static string StripSinhalaSegment(string text)
    {
        if (!MovieTitleFormatter.ContainsSinhala(text))
        {
            return text;
        }

        var stripped = SinhalaSegmentRegex().Replace(text, " ");
        return stripped.Any(char.IsLetterOrDigit) ? stripped : text;
    }

    private static YearMatch? FindLastYear(string text)
    {
        var maxYear = DateTime.UtcNow.Year + 3;
        YearMatch? found = null;

        foreach (Match match in YearRegex().Matches(text))
        {
            if (!int.TryParse(match.Groups[1].Value, out var year) || year < 1900 || year > maxYear)
            {
                continue;
            }

            // A year immediately followed by a colon is part of a title, such as "2001: A Space Odyssey".
            var afterIndex = match.Index + match.Length;
            if (afterIndex < text.Length && text[afterIndex] == ':')
            {
                continue;
            }

            found = new YearMatch(year, match.Index);
        }

        return found;
    }

    private sealed record YearMatch(int Year, int Index);

    [GeneratedRegex(@"\[[^\]]*\]")]
    private static partial Regex BracketGroupRegex();

    [GeneratedRegex(@"(?<!\d)(19\d{2}|20\d{2})(?!\d)")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\b(2160p|1080p|720p|480p|4k|uhd|bluray|blu-ray|brrip|bdrip|webrip|web-dl|webdl|hdrip|dvdrip|hdtv|x264|x265|h264|h265|hevc|av1|aac\d*|ac3|dts|ddp?\d*|10bit|8bit|proper|repack|remux|yts|yify)\b.*$", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseTokenRegex();

    [GeneratedRegex(@"-[A-Za-z0-9]+$")]
    private static partial Regex TrailingGroupRegex();

    [GeneratedRegex(@"\s*[-–—|:]?\s*[\u0D80-\u0DFF\u200C\u200D]+(?:\s+[\u0D80-\u0DFF\u200C\u200D]+)*")]
    private static partial Regex SinhalaSegmentRegex();
}
