using System.Text.RegularExpressions;

namespace MovieListing.Core.Utilities;

/// <summary>Parses TMDB movie IDs and themoviedb.org movie links into a numeric TMDB ID.</summary>
public static partial class TmdbReference
{
    public static bool TryParseMovieId(string? input, out string tmdbId)
    {
        tmdbId = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim().Trim('"');
        if (DirectIdRegex().IsMatch(text))
        {
            tmdbId = text;
            return true;
        }

        var candidate = NormalizeUrl(text);
        if (candidate is null || !Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (!IsTmdbHost(uri.Host))
        {
            return false;
        }

        var match = MoviePathRegex().Match(uri.AbsolutePath);
        if (!match.Success)
        {
            return false;
        }

        tmdbId = match.Groups[1].Value;
        return true;
    }

    private static bool IsTmdbHost(string host) =>
        host.Equals("themoviedb.org", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("www.themoviedb.org", StringComparison.OrdinalIgnoreCase);

    private static string? NormalizeUrl(string text)
    {
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        if (text.StartsWith("//", StringComparison.Ordinal))
        {
            return "https:" + text;
        }

        if (text.StartsWith("www.themoviedb.org/", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("themoviedb.org/", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("www.themoviedb.org", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("themoviedb.org", StringComparison.OrdinalIgnoreCase))
        {
            return "https://" + text;
        }

        return null;
    }

    [GeneratedRegex(@"^\d{1,10}$")]
    private static partial Regex DirectIdRegex();

    [GeneratedRegex(@"^/movie/(\d+)(?:-|/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex MoviePathRegex();
}
