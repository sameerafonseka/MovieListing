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

public sealed class FilmsLkPosterFinder(HttpClient http) : IFilmsLkPosterFinder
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

    private async Task<string?> SearchHtmlAsync(string query, CancellationToken ct)
    {
        try
        {
            using var response = await http
                .GetAsync($"search.php?q={Uri.EscapeDataString(query)}", HttpCompletionOption.ResponseHeadersRead, ct)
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
                href));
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

    private static string CleanText(Match match)
    {
        if (!match.Success)
        {
            return string.Empty;
        }

        var withoutTags = TagRegex().Replace(match.Groups[1].Value, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    private static string AttributeValue(Match match) =>
        match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value).Trim() : string.Empty;

    private static string? ResolvePosterUrl(Uri baseUri, string? image)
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

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
