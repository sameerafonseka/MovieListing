using System.Text.RegularExpressions;

namespace MovieListing.Core.Utilities;

/// <summary>Parses IMDb title references (tt IDs and IMDb title URLs) and builds canonical IMDb links.</summary>
public static partial class ImdbReference
{
    public static bool TryParseImdbId(string? input, out string imdbId)
    {
        imdbId = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim();
        var match = DirectIdRegex().Match(text);
        if (!match.Success)
        {
            match = TitleUrlRegex().Match(text);
        }

        if (!match.Success)
        {
            return false;
        }

        imdbId = "tt" + match.Groups[1].Value;
        return true;
    }

    public static bool IsValidImdbId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && DirectIdRegex().IsMatch(value.Trim());

    public static string GetTitleUrl(string imdbId)
    {
        if (!IsValidImdbId(imdbId))
        {
            return "https://www.imdb.com/";
        }

        var normalized = "tt" + imdbId.Trim()[2..].ToLowerInvariant();
        return $"https://www.imdb.com/title/{normalized}/";
    }

    [GeneratedRegex(@"^tt(\d{7,12})$", RegexOptions.IgnoreCase)]
    private static partial Regex DirectIdRegex();

    [GeneratedRegex(@"^(?:https?://)?(?:[\w-]+\.)*imdb\.com/(?:[a-z]{2}(?:-[a-z]{2})?/)?title/tt(\d{7,12})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TitleUrlRegex();
}
