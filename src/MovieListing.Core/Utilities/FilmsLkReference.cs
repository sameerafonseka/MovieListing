namespace MovieListing.Core.Utilities;

/// <summary>Parses films.lk film page links into a site-relative page path.</summary>
public static class FilmsLkReference
{
    public static bool TryParsePagePath(string? input, out string pagePath)
    {
        pagePath = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim().Trim('"');
        if (text.StartsWith("//", StringComparison.Ordinal))
        {
            text = "https:" + text;
        }
        else if (text.StartsWith('/'))
        {
            return TryGetFilmPath(text, out pagePath);
        }

        string? candidate;
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            candidate = text;
        }
        else if (text.StartsWith("www.films.lk/", StringComparison.OrdinalIgnoreCase) ||
                 text.StartsWith("films.lk/", StringComparison.OrdinalIgnoreCase))
        {
            candidate = "https://" + text;
        }
        else
        {
            return false;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !IsFilmsLkHost(uri.Host))
        {
            return false;
        }

        return TryGetFilmPath(uri, out pagePath);
    }

    private static bool TryGetFilmPath(string relativeOrAbsolute, out string pagePath)
    {
        pagePath = string.Empty;
        if (!Uri.TryCreate(new Uri("https://www.films.lk/"), relativeOrAbsolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !IsFilmsLkHost(uri.Host))
        {
            return false;
        }

        return TryGetFilmPath(uri, out pagePath);
    }

    private static bool TryGetFilmPath(Uri uri, out string pagePath)
    {
        pagePath = string.Empty;
        if (string.IsNullOrWhiteSpace(uri.AbsolutePath) ||
            uri.AbsolutePath == "/" ||
            !uri.AbsolutePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        pagePath = uri.PathAndQuery;
        return true;
    }

    private static bool IsFilmsLkHost(string host) =>
        host.Equals("films.lk", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("www.films.lk", StringComparison.OrdinalIgnoreCase);
}
