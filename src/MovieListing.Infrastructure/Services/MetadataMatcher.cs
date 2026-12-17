using System.Globalization;
using System.Text;
using MovieListing.Core.Models;

namespace MovieListing.Infrastructure.Services;

public enum MatchDecisionKind
{
    NoMatch,
    AutoMatch,
    NeedsReview
}

public sealed record RankedCandidate(OmdbSearchItem Item, double Score, double TitleSimilarity, int? YearDifference);

public sealed record MatchDecision(MatchDecisionKind Kind, OmdbSearchItem? Best, IReadOnlyList<RankedCandidate> RankedCandidates);

/// <summary>Conservative title/year matching. Anything uncertain is sent to the user for review.</summary>
public static class MetadataMatcher
{
    public static MatchDecision Decide(string queryTitle, int? queryYear, IReadOnlyList<OmdbSearchItem> candidates)
    {
        if (candidates.Count == 0)
        {
            return new MatchDecision(MatchDecisionKind.NoMatch, null, []);
        }

        var ranked = candidates
            .Select(c => Rank(queryTitle, queryYear, c))
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.YearDifference ?? 99)
            .ThenBy(c => c.Item.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var top = ranked[0];
        var margin = ranked.Count > 1 ? top.Score - ranked[1].Score : 1.0;
        var auto = IsConfident(top, ranked.Count, margin, queryYear);
        return new MatchDecision(auto ? MatchDecisionKind.AutoMatch : MatchDecisionKind.NeedsReview, auto ? top.Item : null, ranked);
    }

    private static bool IsConfident(RankedCandidate top, int candidateCount, double margin, int? queryYear)
    {
        if (queryYear is { } year)
        {
            if (top.Item.Year is not { } candidateYear)
            {
                return false;
            }

            var yearDifference = Math.Abs(candidateYear - year);
            if (yearDifference == 0)
            {
                return top.TitleSimilarity >= 0.88 && (candidateCount == 1 || margin >= 0.08);
            }

            if (yearDifference == 1)
            {
                return top.TitleSimilarity >= 0.97 && (candidateCount == 1 || margin >= 0.10);
            }

            return false;
        }

        return top.TitleSimilarity >= 0.95 && (candidateCount == 1 || margin >= 0.12);
    }

    private static RankedCandidate Rank(string queryTitle, int? queryYear, OmdbSearchItem candidate)
    {
        var titleSimilarity = Similarity(NormalizeTitle(queryTitle), NormalizeTitle(candidate.Title));
        int? yearDifference = queryYear is { } q && candidate.Year is { } c ? Math.Abs(q - c) : null;

        double score;
        if (queryYear is not null && candidate.Year is not null)
        {
            var yearScore = yearDifference switch
            {
                0 => 1.0,
                1 => 0.6,
                2 => 0.25,
                _ => 0.0
            };
            score = 0.82 * titleSimilarity + 0.18 * yearScore;
        }
        else
        {
            score = titleSimilarity;
        }

        return new RankedCandidate(candidate, score, titleSimilarity, yearDifference);
    }

    public static string NormalizeTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Replace("&", " and ").Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                builder.Append(' ');
                lastWasSpace = true;
            }
        }

        var normalized = builder.ToString().Trim();
        if (normalized.StartsWith("the ", StringComparison.Ordinal))
        {
            normalized = normalized[4..];
        }

        return normalized;
    }

    private static double Similarity(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0)
        {
            return 1;
        }

        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return 1;
        }

        var distance = Levenshtein(a, b);
        return 1.0 - (double)distance / Math.Max(a.Length, b.Length);
    }

    private static int Levenshtein(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
