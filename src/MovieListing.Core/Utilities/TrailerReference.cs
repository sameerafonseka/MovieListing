using System.Text.RegularExpressions;

namespace MovieListing.Core.Utilities;

/// <summary>Validates YouTube trailer links and builds embed and search URLs.</summary>
public static partial class TrailerReference
{
    public static bool IsValidYouTubeKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && KeyRegex().IsMatch(key.Trim());

    public static string GetWatchUrl(string key) => $"https://www.youtube.com/watch?v={key.Trim()}";

    public static string GetEmbedUrl(string key) =>
        $"https://www.youtube-nocookie.com/embed/{key.Trim()}?autoplay=1&rel=0&modestbranding=1&iv_load_policy=3&playsinline=1";

    /// <summary>
    /// Extracts the YouTube video key from a watch, youtu.be, embed or shorts URL, or from a bare 11-character key.
    /// </summary>
    public static bool TryGetYouTubeKey(string? urlOrKey, out string key)
    {
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(urlOrKey))
        {
            return false;
        }

        var text = urlOrKey.Trim().Trim('"');
        if (KeyRegex().IsMatch(text))
        {
            key = text;
            return true;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        if (!IsYouTubeHost(uri.Host))
        {
            return false;
        }

        string? candidate;
        if (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            candidate = uri.AbsolutePath.Trim('/');
        }
        else
        {
            var query = ParseQuery(uri.Query);
            if (query.TryGetValue("v", out var v) && !string.IsNullOrWhiteSpace(v))
            {
                candidate = v;
            }
            else
            {
                var match = EmbedPathRegex().Match(uri.AbsolutePath);
                candidate = match.Success ? match.Groups[1].Value : null;
            }
        }

        if (candidate is not null && KeyRegex().IsMatch(candidate))
        {
            key = candidate;
            return true;
        }

        return false;
    }

    public static string GetYouTubeSearchUrl(string title, int? year)
    {
        var terms = string.IsNullOrWhiteSpace(title) ? "film trailer" : $"{title.Trim()} trailer";
        if (year is { } y && y > 1800)
        {
            terms = $"{title.Trim()} {y} trailer";
        }

        return "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(terms);
    }

    private static bool IsYouTubeHost(string host) =>
        host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("www.youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("m.youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("www.youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var name = Uri.UnescapeDataString(parts[0]);
            var value = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
            values.TryAdd(name, value);
        }

        return values;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}$")]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"^/(?:embed|shorts|live)/([A-Za-z0-9_-]{11})(?:[/?#]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex EmbedPathRegex();
}
