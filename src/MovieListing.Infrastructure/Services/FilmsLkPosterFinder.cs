using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MovieListing.Infrastructure.Services;

/// <summary>Finds a poster on films.lk when OMDb has none or its poster URL is broken.</summary>
public interface IFilmsLkPosterFinder
{
    Task<string?> FindPosterUrlAsync(string title, string? sinhalaTitle, int? year, CancellationToken ct = default);
}

/// <summary>Searches films.lk film pages and reads their metadata for manual matches.</summary>
public interface IFilmsLkClient
{
    Task<IReadOnlyList<FilmsLkSearchResult>> SearchAsync(string query, CancellationToken ct = default);
    Task<FilmsLkMovie?> GetMovieAsync(string pagePath, CancellationToken ct = default);
}

public sealed class FilmsLkPosterFinder(HttpClient http) : IFilmsLkPosterFinder, IFilmsLkClient
{
    private const int MaxHtmlBytes = 4 * 1024 * 1024;

    public async Task<string?> FindPosterUrlAsync(string title, string? sinhalaTitle, int? year, CancellationToken ct = default)
    {
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(sinhalaTitle))
        {
            terms.Add(sinhalaTitle.Trim());
        }

        if (!string.IsNullOrWhiteSpace(title) && !terms.Contains(title.Trim(), StringComparer.Ordinal))
        {
            terms.Add(title.Trim());
        }

        foreach (var term in terms)
        {
            ct.ThrowIfCancellationRequested();
            var html = await SearchHtmlAsync(term, ct).ConfigureAwait(false);
            if (html is null)
            {
                continue;
            }

            var results = FilmsLkSearchParser.Parse(html, http.BaseAddress);
            var match = FilmsLkSearchParser.PickBest(results, title, sinhalaTitle, year);
            if (match?.PosterUrl is not null)
            {
                return match.PosterUrl;
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<FilmsLkSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var html = await SearchHtmlAsync(query.Trim(), ct).ConfigureAwait(false);
        return html is null ? [] : FilmsLkSearchParser.Parse(html, http.BaseAddress);
    }

    public async Task<FilmsLkMovie?> GetMovieAsync(string pagePath, CancellationToken ct = default)
    {
        if (!FilmsLkLinks.TryResolvePageUri(http.BaseAddress, pagePath, out var uri))
        {
            return null;
        }

        var html = await GetHtmlAsync(uri, ct).ConfigureAwait(false);
        return html is null ? null : FilmsLkMoviePageParser.Parse(html, http.BaseAddress, pagePath);
    }

    private Task<string?> SearchHtmlAsync(string query, CancellationToken ct)
    {
        var baseUri = http.BaseAddress ?? new Uri("https://www.films.lk/");
        var uri = new Uri(baseUri, $"search.php?q={Uri.EscapeDataString(query)}");
        return GetHtmlAsync(uri, ct);
    }

    private async Task<string?> GetHtmlAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            using var response = await http
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxHtmlBytes)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length > MaxHtmlBytes)
            {
                return null;
            }

            return Encoding.UTF8.GetString(bytes);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}

public sealed record FilmsLkSearchResult(
    string Title,
    string? SinhalaTitle,
    int? Year,
    string? PosterUrl,
    string? PagePath);

public sealed record FilmsLkMovie(
    string Title,
    string? SinhalaTitle,
    int? Year,
    DateOnly? Released,
    int? RuntimeMinutes,
    string? PosterUrl,
    IReadOnlyList<string> Genres,
    string? Plot,
    string? Director,
    string? Writers,
    string? Actors,
    string? Language,
    string? Country,
    string? PagePath);

internal static partial class FilmsLkLinks
{
    public static bool TryResolvePageUri(Uri? baseAddress, string? pagePath, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(pagePath))
        {
            return false;
        }

        var root = baseAddress ?? new Uri("https://www.films.lk/");
        if (!Uri.TryCreate(root, pagePath.Trim(), out var resolved))
        {
            return false;
        }

        if (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (!resolved.Host.Equals(root.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        uri = resolved;
        return true;
    }

    public static string? NormalizePagePath(Uri? baseAddress, string? pagePath, bool requireFilmPage = false)
    {
        if (!TryResolvePageUri(baseAddress, pagePath, out var uri))
        {
            return null;
        }

        if (requireFilmPage && !uri.AbsolutePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return uri.PathAndQuery;
    }
}

public static partial class FilmsLkSearchParser
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp"
    };

    public static IReadOnlyList<FilmsLkSearchResult> Parse(string html, Uri? baseUri = null)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var root = baseUri ?? new Uri("https://www.films.lk/");
        var results = new List<FilmsLkSearchResult>();

        foreach (Match card in FilmCardRegex().Matches(html))
        {
            var block = card.Value;
            var title = CleanText(TitleRegex().Match(block));
            if (title.Length == 0)
            {
                continue;
            }

            var sinhalaTitle = CleanText(SinhalaRegex().Match(block));
            var image = AttributeValue(SrcRegex().Match(block));
            var href = AttributeValue(HrefRegex().Match(block));
            var meta = MetaRegex().Match(block).Value;
            var yearMatch = YearRegex().Match(meta);
            int? year = yearMatch.Success && int.TryParse(yearMatch.Value, out var parsedYear) ? parsedYear : null;

            var posterUrl = ResolvePosterUrl(root, image);
            results.Add(new FilmsLkSearchResult(
                title,
                sinhalaTitle.Length > 0 ? sinhalaTitle : null,
                year,
                posterUrl,
                FilmsLkLinks.NormalizePagePath(root, href, requireFilmPage: true)));
        }

        return results;
    }

    public static FilmsLkSearchResult? PickBest(
        IReadOnlyList<FilmsLkSearchResult> results,
        string? title,
        string? sinhalaTitle,
        int? year)
    {
        if (results.Count == 0)
        {
            return null;
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        AddNormalized(wanted, title);
        AddNormalized(wanted, sinhalaTitle);
        if (wanted.Count == 0)
        {
            return null;
        }

        var matches = results
            .Where(r => r.PosterUrl is not null)
            .Where(r => wanted.Contains(NormalizeTitle(r.Title)) ||
                        (r.SinhalaTitle is not null && wanted.Contains(NormalizeTitle(r.SinhalaTitle))))
            .ToList();

        if (matches.Count == 0)
        {
            return null;
        }

        if (year is { } wantedYear)
        {
            var exactYear = matches.Where(r => r.Year == wantedYear).ToList();
            if (exactYear.Count > 0)
            {
                matches = exactYear;
            }
            else
            {
                var close = matches.Where(r => r.Year is null || Math.Abs(r.Year.Value - wantedYear) <= 1).ToList();
                if (close.Count == 0)
                {
                    return null;
                }

                matches = close;
            }
        }

        return matches.Count == 1 ? matches[0] : null;
    }

    public static string NormalizeTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (char.IsLetterOrDigit(ch) ||
                category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    private static void AddNormalized(HashSet<string> set, string? value)
    {
        var normalized = NormalizeTitle(value);
        if (normalized.Length > 0)
        {
            set.Add(normalized);
        }
    }

    internal static string CleanText(Match match)
    {
        if (!match.Success)
        {
            return string.Empty;
        }

        return CleanHtmlText(match.Groups[1].Value);
    }

    internal static string CleanHtmlText(string value)
    {
        var withBreaks = BreakRegex().Replace(value, " ");
        var withoutTags = TagRegex().Replace(withBreaks, string.Empty);
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    internal static string AttributeValue(Match match) =>
        match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value).Trim() : string.Empty;

    internal static string? ResolvePosterUrl(Uri baseUri, string? image)
    {
        if (string.IsNullOrWhiteSpace(image) || !Uri.TryCreate(baseUri, image, out var uri))
        {
            return null;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        if (!uri.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!uri.AbsolutePath.Contains("/uploads/films/profiles/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!ImageExtensions.Contains(Path.GetExtension(uri.AbsolutePath)))
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    [GeneratedRegex(@"<a\b[^>]*class=""[^""]*\bfilm-card\b[^""]*""[^>]*>.*?</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex FilmCardRegex();

    [GeneratedRegex(@"<div[^>]*class=""[^""]*film-card__title[^""]*""[^>]*>(.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<div[^>]*class=""[^""]*film-card__sinhala[^""]*""[^>]*>(.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SinhalaRegex();

    [GeneratedRegex(@"<div[^>]*class=""[^""]*film-card__meta[^""]*""[^>]*>(.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex MetaRegex();

    [GeneratedRegex(@"<img\b[^>]*\bsrc=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SrcRegex();

    [GeneratedRegex(@"<a\b[^>]*\bhref=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();

    [GeneratedRegex(@"\b(19|20)\d{2}\b")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}

/// <summary>Reads the metadata shown on a films.lk film page.</summary>
public static partial class FilmsLkMoviePageParser
{
    public static FilmsLkMovie? Parse(string html, Uri? baseUri = null, string? requestedPagePath = null)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var root = baseUri ?? new Uri("https://www.films.lk/");
        var title = FilmsLkSearchParser.CleanText(HeroTitleRegex().Match(html));
        if (title.Length == 0)
        {
            return null;
        }

        var sinhalaTitle = FilmsLkSearchParser.CleanText(HeroSinhalaRegex().Match(html));
        var posterUrl = FilmsLkSearchParser.ResolvePosterUrl(
            root,
            FilmsLkSearchParser.AttributeValue(HeroPosterRegex().Match(html)));

        var rows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match row in SummaryRowRegex().Matches(html))
        {
            var label = FilmsLkSearchParser.CleanHtmlText(row.Groups["label"].Value);
            var value = FilmsLkSearchParser.CleanHtmlText(row.Groups["value"].Value);
            if (label.Length > 0 && value.Length > 0 && !rows.ContainsKey(label))
            {
                rows[label] = value;
            }
        }

        var released = ParseDate(rows.GetValueOrDefault("Released Date"))
            ?? ParseDate(ReleaseDateRegex().Match(html) is { Success: true } dateMatch
                ? FilmsLkSearchParser.CleanHtmlText(dateMatch.Groups[1].Value)
                : null);
        int? year = released?.Year;
        if (year is null)
        {
            var meta = HeroMetaRegex().Match(html);
            if (meta.Success)
            {
                var yearMatch = YearRegex().Match(FilmsLkSearchParser.CleanHtmlText(meta.Groups[1].Value));
                if (yearMatch.Success && int.TryParse(yearMatch.Value, out var parsedYear))
                {
                    year = parsedYear;
                }
            }
        }

        var genres = new List<string>();
        if (rows.GetValueOrDefault("Category") is { } category)
        {
            foreach (var part in category.Split([',', '/', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddDistinct(genres, part);
            }
        }

        var directors = new List<string>();
        var writers = new List<string>();
        var actors = new List<string>();

        foreach (Match item in HeadlineRoleRegex().Matches(html))
        {
            var role = NormalizeRole(item.Groups["role"].Value);
            var name = FilmsLkSearchParser.CleanHtmlText(item.Groups["name"].Value);
            if (name.Length == 0)
            {
                continue;
            }

            ClassifyHeadlineRole(role, name, directors, writers, actors);
        }

        foreach (Match cast in CastNameRegex().Matches(html))
        {
            var name = FilmsLkSearchParser.CleanText(cast);
            if (name.Length > 0)
            {
                AddDistinct(actors, name);
            }
        }

        foreach (Match crew in CrewRowRegex().Matches(html))
        {
            var role = NormalizeRole(FilmsLkSearchParser.CleanHtmlText(crew.Groups["role"].Value));
            var name = FilmsLkSearchParser.CleanHtmlText(crew.Groups["name"].Value);
            if (name.Length == 0)
            {
                continue;
            }

            if (role == "director")
            {
                AddDistinct(directors, name);
            }
            else if (WriterRoles.Contains(role))
            {
                AddDistinct(writers, name);
            }
        }

        var plotParts = new List<string>();
        foreach (Match description in DescriptionRegex().Matches(html))
        {
            var text = FilmsLkSearchParser.CleanText(description);
            if (text.Length > 0)
            {
                plotParts.Add(text);
            }
        }

        var language = rows.GetValueOrDefault("Movie Group");
        if (string.IsNullOrWhiteSpace(language) && sinhalaTitle.Length > 0)
        {
            language = "Sinhala";
        }

        var country = rows.GetValueOrDefault("Country");
        if (string.IsNullOrWhiteSpace(country) &&
            (string.Equals(language, "Sinhala", StringComparison.OrdinalIgnoreCase) || sinhalaTitle.Length > 0))
        {
            country = "Sri Lanka";
        }

        int? runtime = ParseRuntime(rows.GetValueOrDefault("Runtime") ?? rows.GetValueOrDefault("Duration"));
        var pagePath = FilmsLkLinks.NormalizePagePath(root, requestedPagePath, requireFilmPage: false)
            ?? ExtractCanonicalPath(html, root);

        return new FilmsLkMovie(
            title,
            sinhalaTitle.Length > 0 ? sinhalaTitle : null,
            year,
            released,
            runtime,
            posterUrl,
            genres,
            plotParts.Count > 0 ? string.Join(" ", plotParts) : null,
            directors.Count > 0 ? string.Join(", ", directors) : null,
            writers.Count > 0 ? string.Join(", ", writers) : null,
            actors.Count > 0 ? string.Join(", ", actors.Take(20)) : null,
            string.IsNullOrWhiteSpace(language) ? null : language,
            string.IsNullOrWhiteSpace(country) ? null : country,
            pagePath);
    }

    private static readonly HashSet<string> WriterRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "screenplay", "writer", "story", "script", "screenstory", "teleplay"
    };

    private static void ClassifyHeadlineRole(
        string role,
        string name,
        List<string> directors,
        List<string> writers,
        List<string> actors)
    {
        if (role == "director")
        {
            AddDistinct(directors, name);
        }
        else if (WriterRoles.Contains(role))
        {
            AddDistinct(writers, name);
        }
        else if (role.Contains("actor", StringComparison.OrdinalIgnoreCase) ||
                 role.Contains("actress", StringComparison.OrdinalIgnoreCase) ||
                 role is "cast" or "main cast")
        {
            AddDistinct(actors, name);
        }
    }

    private static string NormalizeRole(string role)
    {
        var normalized = role.Trim().TrimEnd(':').Trim().ToLowerInvariant();
        return WhitespaceRegex().Replace(normalized, " ");
    }

    private static void AddDistinct(List<string> values, string value)
    {
        if (!values.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            values.Add(value);
        }
    }

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string[] formats = ["dd MMM yyyy", "d MMM yyyy", "yyyy-MM-dd", "dd MMMM yyyy", "d MMMM yyyy", "yyyy"];
        return DateOnly.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    private static int? ParseRuntime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var hours = 0;
        var hourMatch = HourRegex().Match(value);
        if (hourMatch.Success && int.TryParse(hourMatch.Groups[1].Value, out var parsedHours))
        {
            hours = parsedHours;
        }

        var minutes = 0;
        var minuteMatch = MinuteRegex().Match(value);
        if (minuteMatch.Success && int.TryParse(minuteMatch.Groups[1].Value, out var parsedMinutes))
        {
            minutes = parsedMinutes;
        }
        else if (hours == 0 && int.TryParse(value.Trim(), out var totalMinutes))
        {
            minutes = totalMinutes;
        }

        var total = hours * 60 + minutes;
        return total > 0 ? total : null;
    }

    private static string? ExtractCanonicalPath(string html, Uri baseUri)
    {
        var canonical = CanonicalLinkRegex().Match(html);
        if (canonical.Success)
        {
            var path = FilmsLkLinks.NormalizePagePath(baseUri, FilmsLkSearchParser.AttributeValue(canonical));
            if (path is not null)
            {
                return path;
            }
        }

        return null;
    }

    [GeneratedRegex(@"<h1[^>]*class=""[^""]*film-hero__title[^""]*""[^>]*>(.*?)</h1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeroTitleRegex();

    [GeneratedRegex(@"<p[^>]*class=""[^""]*film-hero__sinhala[^""]*""[^>]*>(.*?)</p>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeroSinhalaRegex();

    [GeneratedRegex(@"<div[^>]*class=""[^""]*film-hero__poster[^""]*""[^>]*>\s*<img[^>]*\bsrc=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeroPosterRegex();

    [GeneratedRegex(@"<div[^>]*class=""[^""]*summary-grid__row[^""]*""[^>]*>\s*<span[^>]*>(?<label>.*?)</span>\s*<strong[^>]*>(?<value>.*?)</strong>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SummaryRowRegex();

    [GeneratedRegex(@"Released:\s*<strong>(.*?)</strong>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ReleaseDateRegex();

    [GeneratedRegex(@"film-hero__meta[^>]*>(.*?)</p>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeroMetaRegex();

    [GeneratedRegex(@"<span[^>]*class=""[^""]*summary-headline__role[^""]*""[^>]*>(?<role>.*?)</span>\s*(?<name><a[^>]*>.*?</a>|[^<]+)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeadlineRoleRegex();

    [GeneratedRegex(@"<div[^>]*class=""[^""]*people-card__name[^""]*""[^>]*>(.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CastNameRegex();

    [GeneratedRegex(@"<span[^>]*class=""[^""]*crew-row__role[^""]*""[^>]*>(?<role>.*?)</span>\s*<span[^>]*class=""[^""]*crew-row__name[^""]*""[^>]*>(?<name>.*?)</span>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CrewRowRegex();

    [GeneratedRegex(@"<p[^>]*class=""[^""]*film-description[^""]*""[^>]*>(.*?)</p>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DescriptionRegex();

    [GeneratedRegex(@"<link[^>]*rel=""canonical""[^>]*href=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex CanonicalLinkRegex();

    [GeneratedRegex(@"(\d+)\s*(?:h|hr|hrs|hour|hours)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HourRegex();

    [GeneratedRegex(@"(\d+)\s*(?:m|min|mins|minute|minutes)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MinuteRegex();

    [GeneratedRegex(@"\b(19|20)\d{2}\b")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
