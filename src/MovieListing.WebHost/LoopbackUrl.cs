namespace MovieListing.WebHost;

/// <summary>
/// Validates the browser address used by the tray host. The app has no authentication, so the tray host
/// must never listen on a non-loopback interface even if its configuration asks it to.
/// </summary>
public static class LoopbackUrl
{
    public const string Default = "http://127.0.0.1:5187";

    public static Uri Normalize(string? configuredUrl)
    {
        var raw = string.IsNullOrWhiteSpace(configuredUrl) ? Default : configuredUrl.Trim();
        if (raw.Contains(';'))
        {
            throw new FormatException("MovieListing can listen on one URL only. Set Url to a single loopback address such as http://127.0.0.1:5187.");
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new FormatException($"The configured URL '{raw}' is not a valid http or https address.");
        }

        if (!uri.IsLoopback)
        {
            throw new FormatException($"MovieListing.Tray only listens on this PC, but the configured URL '{raw}' is not a loopback address. Use an address such as http://127.0.0.1:5187.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath is not ("" or "/")
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new FormatException($"The configured URL '{raw}' must contain only the scheme, loopback host and optional port, for example http://127.0.0.1:5187.");
        }

        return new UriBuilder(uri) { Path = "/" }.Uri;
    }

    public static string NormalizeString(string? configuredUrl) => Normalize(configuredUrl).AbsoluteUri;
}
