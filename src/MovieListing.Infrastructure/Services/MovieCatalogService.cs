using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

public sealed class MovieCatalogService(IDbContextFactory<MovieListingDbContext> dbFactory) : IMovieCatalogService
{
    public async Task<MovieListResult> SearchAsync(MovieQuery query, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var libraryCount = await db.Movies.CountAsync(ct).ConfigureAwait(false);
        IQueryable<Movie> filtered = db.Movies.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var pattern = $"%{term}%";
            filtered = filtered.Where(m =>
                EF.Functions.Like(m.Title, pattern) ||
                (m.OriginalTitle != null && EF.Functions.Like(m.OriginalTitle, pattern)) ||
                (m.Director != null && EF.Functions.Like(m.Director, pattern)) ||
                (m.Actors != null && EF.Functions.Like(m.Actors, pattern)));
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

        if (query.ConflictsOnly)
        {
            filtered = filtered.Where(m => m.State == MetadataState.Conflict);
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
            MovieSort.YearDesc => filtered.OrderBy(m => m.Year == null).ThenByDescending(m => m.Year).ThenBy(m => m.Title),
            MovieSort.ImdbDesc => filtered.OrderBy(m => m.ImdbRating == null).ThenByDescending(m => m.ImdbRating).ThenBy(m => m.Title),
            MovieSort.AddedDesc => filtered.OrderByDescending(m => m.AddedUtc).ThenBy(m => m.Title),
            MovieSort.RuntimeAsc => filtered.OrderBy(m => m.RuntimeMinutes == null).ThenBy(m => m.RuntimeMinutes).ThenBy(m => m.Title),
            _ => filtered.OrderBy(m => m.Title)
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
            .FirstOrDefaultAsync(m => m.Id == id, ct)
            .ConfigureAwait(false);
    }

    public async Task<LibraryStats> GetStatsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var states = await db.Movies.AsNoTracking()
            .GroupBy(m => m.State)
            .Select(g => new { State = g.Key, Count = g.Count() })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var total = states.Sum(s => s.Count);
        int Count(MetadataState state) => states.FirstOrDefault(s => s.State == state)?.Count ?? 0;

        var average = await db.Movies.AsNoTracking()
            .Where(m => m.ImdbRating != null)
            .AverageAsync(m => (double?)m.ImdbRating, ct)
            .ConfigureAwait(false);

        var lastScan = await db.LibraryFolders.AsNoTracking()
            .Where(f => f.LastScanUtc != null)
            .MaxAsync(f => f.LastScanUtc, ct)
            .ConfigureAwait(false);

        var folderCount = await db.LibraryFolders.CountAsync(ct).ConfigureAwait(false);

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

    public async Task<IReadOnlyList<string>> GetGenresAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.MovieGenres.AsNoTracking()
            .Select(g => g.Name)
            .Distinct()
            .OrderBy(g => g)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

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
