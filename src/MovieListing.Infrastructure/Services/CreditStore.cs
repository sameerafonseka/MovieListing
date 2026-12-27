using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

/// <summary>
/// Links extracted credits to shared <see cref="Person"/> rows and reconciles a film's credits in place.
/// </summary>
internal static class CreditStore
{
    private const int CharacterMaxLength = 512;
    private const int JobMaxLength = 256;

    private sealed record Desired(string Key, string Name, CreditRole Role, string? Character, int? Order, string? Job);

    /// <summary>
    /// Replaces the film's credits with <paramref name="credits"/> on the tracked context. Existing credit rows
    /// are updated in place so EF never inserts a row with a key it is also deleting. Call SaveChanges, then
    /// <see cref="RemoveOrphanPeopleAsync"/>, from the caller.
    /// </summary>
    public static async Task ApplyAsync(
        MovieListingDbContext db,
        Movie movie,
        IReadOnlyList<PersonCredit> credits,
        CancellationToken ct = default)
    {
        var desired = Normalize(credits);
        var collection = db.Entry(movie).Collection(m => m.MovieCredits);
        if (!collection.IsLoaded)
        {
            await collection.LoadAsync(ct).ConfigureAwait(false);
        }

        var existing = movie.MovieCredits.ToList();
        if (desired.Count == 0 && existing.Count == 0)
        {
            return;
        }

        var keys = desired.Select(d => d.Key).Distinct(StringComparer.Ordinal).ToList();
        var people = new Dictionary<string, Person>(StringComparer.Ordinal);

        // Include people added in this context but not saved yet: a backfill batch links several films before SaveChanges,
        // and a query alone would not see rows that are still pending and would try to insert the same person twice.
        foreach (var local in db.People.Local)
        {
            if (keys.Contains(local.NormalizedName))
            {
                people[local.NormalizedName] = local;
            }
        }

        if (keys.Count > 0)
        {
            var stored = await db.People
                .Where(p => keys.Contains(p.NormalizedName))
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var person in stored)
            {
                people.TryAdd(person.NormalizedName, person);
            }
        }

        foreach (var item in desired)
        {
            if (people.TryGetValue(item.Key, out var found))
            {
                AdoptDisplayName(found, item.Name);
                continue;
            }

            var person = new Person { Name = item.Name, NormalizedName = item.Key };
            db.People.Add(person);
            people[item.Key] = person;
        }

        var kept = new HashSet<(Guid PersonId, CreditRole Role)>();
        foreach (var item in desired)
        {
            var person = people[item.Key];
            var match = existing.FirstOrDefault(c => c.PersonId == person.Id && c.Role == item.Role);
            if (match is not null)
            {
                match.Character = Truncate(item.Character, CharacterMaxLength);
                match.Order = item.Order;
                match.Job = Truncate(item.Job, JobMaxLength);
                kept.Add((match.PersonId, match.Role));
                continue;
            }

            movie.MovieCredits.Add(new MovieCredit
            {
                MovieId = movie.Id,
                PersonId = person.Id,
                Role = item.Role,
                Character = Truncate(item.Character, CharacterMaxLength),
                Order = item.Order,
                Job = Truncate(item.Job, JobMaxLength)
            });
            kept.Add((person.Id, item.Role));
        }

        foreach (var credit in existing)
        {
            if (!kept.Contains((credit.PersonId, credit.Role)))
            {
                movie.MovieCredits.Remove(credit);
            }
        }
    }

    /// <summary>Deletes people no film is credited to any more.</summary>
    public static Task<int> RemoveOrphanPeopleAsync(MovieListingDbContext db, CancellationToken ct = default) =>
        db.People.Where(p => !p.Credits.Any()).ExecuteDeleteAsync(ct);

    /// <summary>
    /// Fills credits for films saved before people were indexed, from the Director, Writers and Actors
    /// names that are already stored. Makes no network calls and is safe to run on every start.
    /// </summary>
    public static async Task BackfillAsync(MovieListingDbContext db, CancellationToken ct = default)
    {
        // Very old catalogs can predate the people columns on Movies; there is nothing to backfill there.
        if (!await HasLegacyPeopleColumnsAsync(db, ct).ConfigureAwait(false))
        {
            return;
        }

        while (true)
        {
            var movies = await db.Movies
                .Where(m => !m.MovieCredits.Any() &&
                            ((m.Director != null && m.Director != "") ||
                             (m.Writers != null && m.Writers != "") ||
                             (m.Actors != null && m.Actors != "")))
                .OrderBy(m => m.Id)
                .Take(200)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (movies.Count == 0)
            {
                return;
            }

            foreach (var movie in movies)
            {
                var credits = PersonNames.FromNameLists(movie.Director, movie.Writers, movie.Actors);
                await ApplyAsync(db, movie, credits, ct).ConfigureAwait(false);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await RemoveOrphanPeopleAsync(db, ct).ConfigureAwait(false);
            db.ChangeTracker.Clear();
        }
    }

    private static async Task<bool> HasLegacyPeopleColumnsAsync(MovieListingDbContext db, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        try
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info(\"Movies\");";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                columns.Add(reader.GetString(1));
            }

            return columns.Contains("Director") && columns.Contains("Writers") && columns.Contains("Actors");
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private static List<Desired> Normalize(IReadOnlyList<PersonCredit> credits)
    {
        var result = new List<Desired>();
        var index = new Dictionary<(string Key, CreditRole Role), int>();
        foreach (var credit in credits)
        {
            var name = PersonNames.Clean(credit.Name);
            var key = PersonNames.Normalize(name);
            if (key.Length == 0 || key.Equals("n/a", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var character = string.IsNullOrWhiteSpace(credit.Character) ? null : PersonNames.Clean(credit.Character);
            var job = string.IsNullOrWhiteSpace(credit.Job) ? null : PersonNames.Clean(credit.Job);
            var identity = (key, credit.Role);
            if (index.TryGetValue(identity, out var at))
            {
                var existing = result[at];
                var preferredName = Prefers(name, existing.Name) ? name : existing.Name;
                result[at] = existing with
                {
                    Name = preferredName,
                    Character = existing.Character ?? character,
                    Order = existing.Order is null ? credit.Order : credit.Order is null ? existing.Order : Math.Min(existing.Order.Value, credit.Order.Value),
                    Job = MergeJobs(existing.Job, job)
                };
                continue;
            }

            index[identity] = result.Count;
            result.Add(new Desired(key, name, credit.Role, character, credit.Order, job));
        }

        return result;
    }

    /// <summary>True when <paramref name="candidate"/> is a better display form than <paramref name="current"/>.</summary>
    private static bool Prefers(string candidate, string current)
    {
        if (string.Equals(candidate, current, StringComparison.Ordinal))
        {
            return false;
        }

        var currentIsShouting = current.Equals(current.ToUpperInvariant(), StringComparison.Ordinal) &&
                                !current.Equals(current.ToLowerInvariant(), StringComparison.Ordinal);
        var candidateIsShouting = candidate.Equals(candidate.ToUpperInvariant(), StringComparison.Ordinal) &&
                                  !candidate.Equals(candidate.ToLowerInvariant(), StringComparison.Ordinal);
        return currentIsShouting && !candidateIsShouting;
    }

    private static void AdoptDisplayName(Person person, string candidate)
    {
        if (Prefers(candidate, person.Name))
        {
            person.Name = candidate;
        }
    }

    private static string? MergeJobs(string? existing, string? incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming))
        {
            return existing;
        }

        if (string.IsNullOrWhiteSpace(existing))
        {
            return incoming;
        }

        var parts = existing.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (parts.Contains(incoming, StringComparer.OrdinalIgnoreCase))
        {
            return existing;
        }

        parts.Add(incoming);
        return string.Join(", ", parts);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength].TrimEnd();
    }
}
