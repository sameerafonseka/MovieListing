using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MovieListing.Core.Models;

namespace MovieListing.Core.Utilities;

/// <summary>Name cleanup and the name-list splitting shared by metadata sources.</summary>
public static partial class PersonNames
{
    public const int MaxNameLength = 256;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    /// <summary>Trims and collapses whitespace for display.</summary>
    public static string Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var clean = WhitespaceRegex().Replace(name, " ").Trim();
        return clean.Length > MaxNameLength ? clean[..MaxNameLength].Trim() : clean;
    }

    /// <summary>
    /// The key people are matched on: display cleanup, Unicode decomposition with diacritics
    /// removed, and invariant lower-casing.
    /// </summary>
    public static string Normalize(string? name)
    {
        var clean = Clean(name);
        if (clean.Length == 0)
        {
            return string.Empty;
        }

        var decomposed = clean.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(ch);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    /// <summary>Splits comma-separated name lists such as OMDb's "Writer" and "Actors" fields.</summary>
    public static IReadOnlyList<string> Split(string? names)
    {
        if (string.IsNullOrWhiteSpace(names))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var clean = Clean(part);
            if (clean.Length == 0 || clean.Equals("N/A", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (seen.Add(clean))
            {
                result.Add(clean);
            }
        }

        return result;
    }

    /// <summary>Builds director, writer and cast credits (in that order) from comma-separated name lists.</summary>
    public static IReadOnlyList<PersonCredit> FromNameLists(string? directors, string? writers, string? actors)
    {
        var credits = new List<PersonCredit>();
        foreach (var name in Split(directors))
        {
            credits.Add(new PersonCredit(name, CreditRole.Director));
        }

        foreach (var name in Split(writers))
        {
            credits.Add(new PersonCredit(name, CreditRole.Writer));
        }

        var order = 0;
        foreach (var name in Split(actors))
        {
            credits.Add(new PersonCredit(name, CreditRole.Actor, Order: order));
            order++;
        }

        return credits;
    }

    /// <summary>Adds a credit unless the same person already has that role; returns the existing credit when present.</summary>
    public static PersonCredit Merge(IList<PersonCredit> credits, PersonCredit incoming)
    {
        var name = Clean(incoming.Name);
        for (var i = 0; i < credits.Count; i++)
        {
            var existing = credits[i];
            if (existing.Role == incoming.Role &&
                string.Equals(Clean(existing.Name), name, StringComparison.OrdinalIgnoreCase))
            {
                var job = MergeJobs(existing.Job, incoming.Job);
                var character = string.IsNullOrWhiteSpace(existing.Character) ? incoming.Character : existing.Character;
                var order = existing.Order ?? incoming.Order;
                var merged = existing with { Name = name, Character = character, Order = order, Job = job };
                credits[i] = merged;
                return merged;
            }
        }

        var created = incoming with { Name = name };
        credits.Add(created);
        return created;
    }

    private static string? MergeJobs(string? existing, string? incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming))
        {
            return existing;
        }

        if (string.IsNullOrWhiteSpace(existing))
        {
            return incoming.Trim();
        }

        var parts = existing.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (parts.Contains(incoming.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return existing;
        }

        parts.Add(incoming.Trim());
        return string.Join(", ", parts);
    }
}
