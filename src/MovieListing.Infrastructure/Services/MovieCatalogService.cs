using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

public sealed class MovieCatalogService(
    IDbContextFactory<MovieListingDbContext> dbFactory,
    ILibraryChangeNotifier notifier) : IMovieCatalogService
{
    public async Task<MovieListResult> SearchAsync(MovieQuery query, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        IQueryable<Movie> scoped = ScopedMovies(db, query.LibraryId, query.PlaylistId);

        var libraryCount = await scoped.CountAsync(ct).ConfigureAwait(false);
        IQueryable<Movie> filtered = scoped;

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var pattern = $"%{term}%";
            var normalized = PersonNames.Normalize(term);
            filtered = filtered.Where(m =>
                EF.Functions.Like(m.Title, pattern) ||
                (m.OriginalTitle != null && EF.Functions.Like(m.OriginalTitle, pattern)) ||
                (m.Director != null && EF.Functions.Like(m.Director, pattern)) ||
                (m.Writers != null && EF.Functions.Like(m.Writers, pattern)) ||
                (m.Actors != null && EF.Functions.Like(m.Actors, pattern)) ||
                (normalized.Length > 0 && m.MovieCredits.Any(c => c.Person!.NormalizedName.Contains(normalized))));
        }

        if (query.Role is { } roleFilter && query.PersonIds.Count == 0)
        {
            filtered = filtered.Where(m => m.MovieCredits.Any(c => c.Role == roleFilter));
        }

        if (query.PersonIds.Count > 0)
        {
            // Every selected person must be credited on the film; adding another person narrows the result.
            foreach (var personId in query.PersonIds.Distinct().ToList())
            {
                var id = personId;
                if (query.Role is { } role)
                {
                    filtered = filtered.Where(m => m.MovieCredits.Any(c => c.PersonId == id && c.Role == role));
                }
                else
                {
                    filtered = filtered.Where(m => m.MovieCredits.Any(c => c.PersonId == id));
                }
            }
        }

        if (query.MinImdbRating is { } minRating)
        {
            filtered = filtered.Where(m => m.ImdbRating != null && m.ImdbRating >= minRating);
        }

        if (query.ParentalRatings.Count > 0)
        {
            var ratings = query.ParentalRatings.ToList();
            filtered = filtered.Where(m => ratings.Contains(m.ParentalRating));
        }

        if (query.SexNuditySeverities.Count > 0)
        {
            var severities = query.SexNuditySeverities.Distinct().ToList();
            filtered = filtered.Where(m => severities.Contains(m.SexNuditySeverity));
        }

        if (query.ViolenceSeverities.Count > 0)
        {
            var severities = query.ViolenceSeverities.Distinct().ToList();
            filtered = filtered.Where(m => severities.Contains(m.ViolenceSeverity));
        }

        if (query.Languages.Count > 0)
        {
            var languages = query.Languages
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // A film matches when its comma-separated OMDb language list contains any selected language.
            Expression<Func<Movie, bool>>? languageFilter = null;
            foreach (var language in languages)
            {
                var pattern = $"%{language}%";
                Expression<Func<Movie, bool>> clause = m =>
                    m.Language != null && EF.Functions.Like(m.Language, pattern);
                languageFilter = languageFilter is null ? clause : OrElse(languageFilter, clause);
            }

            if (languageFilter is not null)
            {
                filtered = filtered.Where(languageFilter);
            }
        }

        if (query.YearFrom is { } yearFrom)
        {
            filtered = filtered.Where(m => m.Year != null && m.Year >= yearFrom);
        }

        if (query.YearTo is { } yearTo)
        {
            filtered = filtered.Where(m => m.Year != null && m.Year <= yearTo);
        }

        if (query.MaxRuntimeMinutes is { } maxRuntime)
        {
            filtered = filtered.Where(m => m.RuntimeMinutes != null && m.RuntimeMinutes <= maxRuntime);
        }

        if (query.NeedsAttentionOnly)
        {
            filtered = filtered.Where(m => m.State != MetadataState.Matched);
        }

        if (query.Genres.Count > 0)
        {
            var genres = query.Genres.Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
            // A film matches when it has at least one of the selected genres.
            filtered = filtered.Where(m => m.MovieGenres.Any(g => genres.Contains(g.Name)));
        }

        var total = await filtered.CountAsync(ct).ConfigureAwait(false);

        filtered = query.Sort switch
        {
            MovieSort.YearDesc => filtered.OrderBy(m => m.Year == null).ThenByDescending(m => m.Year).ThenBy(m => m.Title).ThenBy(m => m.Id),
            MovieSort.ImdbDesc => filtered.OrderBy(m => m.ImdbRating == null).ThenByDescending(m => m.ImdbRating).ThenBy(m => m.Title).ThenBy(m => m.Id),
            MovieSort.AddedDesc => filtered.OrderByDescending(m => m.AddedUtc).ThenBy(m => m.Title).ThenBy(m => m.Id),
            MovieSort.RuntimeAsc => filtered.OrderBy(m => m.RuntimeMinutes == null).ThenBy(m => m.RuntimeMinutes).ThenBy(m => m.Title).ThenBy(m => m.Id),
            _ => filtered.OrderBy(m => m.Title).ThenBy(m => m.Id)
        };

        var items = await filtered
            .Skip(Math.Max(0, query.Skip))
            .Take(Math.Clamp(query.Take, 1, 240))
            .Include(m => m.MovieGenres)
            .AsNoTracking()
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return new MovieListResult
        {
            Items = items,
            TotalCount = total,
            LibraryCount = libraryCount,
            Skip = Math.Max(0, query.Skip)
        };
    }

    public async Task<Movie?> GetMovieAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Movies.AsNoTracking()
            .Include(m => m.MovieGenres)
            .Include(m => m.LibraryFolder)
            .ThenInclude(f => f!.Library)
            .FirstOrDefaultAsync(m => m.Id == id, ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> RemoveMovieAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var folderPath = await db.Movies.AsNoTracking()
            .Where(m => m.Id == id)
            .Select(m => m.FolderPath)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (folderPath is null)
        {
            return false;
        }

        // The same film folder can be indexed in several libraries, so remove every row for it.
        // Only the catalog rows change; the video, NFO, poster and backup files stay untouched.
        var rows = await db.Movies
            .Where(m => m.FolderPath == folderPath)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        db.Movies.RemoveRange(rows);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();
        return true;
    }

    public Task<LibraryStats> GetStatsAsync(Guid? libraryId = null, CancellationToken ct = default) =>
        GetStatsAsync(libraryId, playlistId: null, ct);

    public async Task<LibraryStats> GetStatsAsync(Guid? libraryId, Guid? playlistId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        IQueryable<Movie> movies = playlistId is { } pid
            ? PlaylistMovies(db, pid)
            : libraryId is { } id
                ? db.Movies.AsNoTracking().Where(m => m.LibraryFolder!.LibraryId == id)
                : AllMoviesUnique(db);

        var states = await movies
            .GroupBy(m => m.State)
            .Select(g => new { State = g.Key, Count = g.Count() })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var total = states.Sum(s => s.Count);
        int Count(MetadataState state) => states.FirstOrDefault(s => s.State == state)?.Count ?? 0;

        var average = await movies
            .Where(m => m.ImdbRating != null)
            .AverageAsync(m => (double?)m.ImdbRating, ct)
            .ConfigureAwait(false);

        var folderCount = 0;
        DateTime? lastScan = null;
        if (playlistId is null)
        {
            IQueryable<LibraryFolder> folders = db.LibraryFolders.AsNoTracking();
            if (libraryId is { } folderLibraryId)
            {
                folders = folders.Where(f => f.LibraryId == folderLibraryId);
            }

            lastScan = await folders
                .Where(f => f.LastScanUtc != null)
                .MaxAsync(f => f.LastScanUtc, ct)
                .ConfigureAwait(false);
            folderCount = await folders.CountAsync(ct).ConfigureAwait(false);
        }

        return new LibraryStats
        {
            TotalMovies = total,
            Matched = Count(MetadataState.Matched),
            NotFetched = Count(MetadataState.NotFetched),
            NeedsReview = Count(MetadataState.NeedsReview),
            Failed = Count(MetadataState.Failed),
            Conflicts = Count(MetadataState.Conflict),
            FolderCount = folderCount,
            AverageImdb = average,
            LastScanUtc = lastScan
        };
    }

    public Task<IReadOnlyList<string>> GetGenresAsync(Guid? libraryId = null, CancellationToken ct = default) =>
        GetGenresAsync(libraryId, playlistId: null, ct);

    public async Task<IReadOnlyList<string>> GetGenresAsync(Guid? libraryId, Guid? playlistId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IQueryable<MovieGenre> genres = playlistId is { } pid
            ? PlaylistMovies(db, pid).SelectMany(m => m.MovieGenres)
            : libraryId is { } id
                ? db.MovieGenres.AsNoTracking().Where(g => g.Movie!.LibraryFolder!.LibraryId == id)
                : AllMoviesUnique(db).SelectMany(m => m.MovieGenres);

        return await genres
            .Select(g => g.Name)
            .Distinct()
            .OrderBy(g => g)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PersonSummary>> SearchPeopleAsync(
        string? term,
        Guid? libraryId = null,
        Guid? playlistId = null,
        int limit = 8,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var normalized = PersonNames.Normalize(term);
        var take = Math.Clamp(limit, 1, 50);

        var credits = ScopedMovies(db, libraryId, playlistId)
            .SelectMany(m => m.MovieCredits)
            .Select(c => new
            {
                c.PersonId,
                c.Person!.Name,
                c.Person.NormalizedName,
                c.Role,
                FolderPath = c.Movie!.FolderPath
            });
        if (normalized.Length > 0)
        {
            credits = credits.Where(c => c.NormalizedName.Contains(normalized));
        }

        var rows = await credits.ToListAsync(ct).ConfigureAwait(false);
        return rows
            .GroupBy(r => r.PersonId)
            .Select(g => new
            {
                Summary = new PersonSummary
                {
                    Id = g.Key,
                    Name = g.First().Name,
                    MovieCount = g.Select(r => r.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    Roles = g.Select(r => r.Role).Distinct().OrderBy(r => r).ToList(),
                    RoleCounts = g.GroupBy(r => r.Role).ToDictionary(
                        rg => rg.Key,
                        rg => rg.Select(r => r.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase).Count())
                },
                Normalized = g.First().NormalizedName
            })
            .OrderBy(p => normalized.Length > 0 ? MatchRank(p.Normalized, normalized) : 0)
            .ThenByDescending(p => p.Summary.MovieCount)
            .ThenBy(p => p.Summary.Name, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .Select(p => p.Summary)
            .ToList();
    }

    public async Task<PersonSummary?> GetPersonAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var person = await db.People.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            .ConfigureAwait(false);
        if (person is null)
        {
            return null;
        }

        var rows = await db.MovieCredits.AsNoTracking()
            .Where(c => c.PersonId == id)
            .Select(c => new { c.Role, FolderPath = c.Movie!.FolderPath })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (rows.Count == 0)
        {
            // The person only remains as a row after their last film was removed or re-matched.
            return null;
        }

        return new PersonSummary
        {
            Id = person.Id,
            Name = person.Name,
            MovieCount = rows.Select(r => r.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            Roles = rows.Select(r => r.Role).Distinct().OrderBy(r => r).ToList(),
            RoleCounts = rows.GroupBy(r => r.Role).ToDictionary(
                rg => rg.Key,
                rg => rg.Select(r => r.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase).Count())
        };
    }

    public async Task<IReadOnlyList<MovieCredit>> GetMovieCreditsAsync(Guid movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.MovieCredits.AsNoTracking()
            .Where(c => c.MovieId == movieId)
            .Include(c => c.Person)
            .OrderBy(c => c.Role)
            .ThenBy(c => c.Order == null ? int.MaxValue : c.Order.Value)
            .ThenBy(c => c.Person!.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    private static int MatchRank(string normalizedName, string normalizedTerm)
    {
        if (normalizedName.StartsWith(normalizedTerm, StringComparison.Ordinal))
        {
            return 0;
        }

        var at = normalizedName.IndexOf(normalizedTerm, StringComparison.Ordinal);
        if (at > 0 && normalizedName[at - 1] == ' ')
        {
            return 1;
        }

        return 2;
    }

    private static IQueryable<Movie> ScopedMovies(MovieListingDbContext db, Guid? libraryId, Guid? playlistId) =>
        playlistId is { } playlistIdValue
            ? PlaylistMovies(db, playlistIdValue)
            : libraryId is { } libraryIdValue
                ? db.Movies.AsNoTracking().Where(m => m.LibraryFolder!.LibraryId == libraryIdValue)
                : AllMoviesUnique(db);

    /// <summary>
    /// Films saved in a playlist, resolved to the single representative index row per film folder
    /// so a film indexed in several libraries appears once.
    /// </summary>
    private static IQueryable<Movie> PlaylistMovies(MovieListingDbContext db, Guid playlistId) =>
        AllMoviesUnique(db).Where(m =>
            db.PlaylistItems.Any(i => i.PlaylistId == playlistId && i.FolderPath == m.FolderPath));

    /// <summary>
    /// The same physical film folder can belong to several libraries and is therefore indexed once
    /// per library. For the "All films" view, keep a single representative row per folder, preferring
    /// the row with the most complete metadata.
    /// </summary>
    private static IQueryable<Movie> AllMoviesUnique(MovieListingDbContext db) =>
        db.Movies.FromSqlRaw("""
            SELECT *
            FROM "Movies"
            WHERE "Id" IN (
                SELECT "Id"
                FROM (
                    SELECT
                        "Id",
                        ROW_NUMBER() OVER (
                            PARTITION BY "FolderPath"
                            ORDER BY
                                CASE WHEN "State" = 1 THEN 0 ELSE 1 END,
                                CASE WHEN "MetadataFetchedUtc" IS NULL THEN 1 ELSE 0 END,
                                "MetadataFetchedUtc" DESC,
                                "LastScannedUtc" DESC,
                                "Id" ASC
                        ) AS "RowNumber"
                    FROM "Movies"
                )
                WHERE "RowNumber" = 1
            )
            """).AsNoTracking();

    private static Expression<Func<T, bool>> OrElse<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        var parameter = Expression.Parameter(typeof(T), "x");
        var replacer = new ParameterReplacer(parameter);
        var body = Expression.OrElse(replacer.Visit(left.Body), replacer.Visit(right.Body));
        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression parameter) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node.Type == parameter.Type ? parameter : base.VisitParameter(node);
    }
}
