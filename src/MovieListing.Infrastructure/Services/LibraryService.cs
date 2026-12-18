using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

public sealed class LibraryService(
    IDbContextFactory<MovieListingDbContext> dbFactory,
    ILibraryChangeNotifier notifier) : ILibraryService
{
    public const int MaxNameLength = 100;

    public async Task<IReadOnlyList<LibrarySummary>> GetLibrariesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var libraries = await db.Libraries.AsNoTracking()
            .OrderBy(l => l.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var folderStats = await db.LibraryFolders.AsNoTracking()
            .GroupBy(f => f.LibraryId)
            .Select(g => new
            {
                LibraryId = g.Key,
                FolderCount = g.Count(),
                LastScanUtc = g.Max(f => f.LastScanUtc)
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var movieStats = await db.Movies.AsNoTracking()
            .GroupBy(m => m.LibraryFolder!.LibraryId)
            .Select(g => new { LibraryId = g.Key, MovieCount = g.Count() })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return libraries.Select(library =>
        {
            var folders = folderStats.FirstOrDefault(f => f.LibraryId == library.Id);
            var movies = movieStats.FirstOrDefault(m => m.LibraryId == library.Id);
            return new LibrarySummary
            {
                Id = library.Id,
                Name = library.Name,
                FolderCount = folders?.FolderCount ?? 0,
                MovieCount = movies?.MovieCount ?? 0,
                LastScanUtc = folders?.LastScanUtc
            };
        }).ToList();
    }

    public async Task<LibrarySummary?> GetLibraryAsync(Guid id, CancellationToken ct = default)
    {
        var libraries = await GetLibrariesAsync(ct).ConfigureAwait(false);
        return libraries.FirstOrDefault(l => l.Id == id);
    }

    public async Task<LibrarySummary> CreateLibraryAsync(string name, CancellationToken ct = default)
    {
        var normalized = NormalizeName(name);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await EnsureUniqueNameAsync(db, normalized, excludeId: null, ct).ConfigureAwait(false);

        var library = new Library
        {
            Id = Guid.NewGuid(),
            Name = normalized,
            CreatedUtc = DateTime.UtcNow
        };
        db.Libraries.Add(library);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();

        return new LibrarySummary
        {
            Id = library.Id,
            Name = library.Name,
            FolderCount = 0,
            MovieCount = 0,
            LastScanUtc = null
        };
    }

    public async Task<LibrarySummary> RenameLibraryAsync(Guid id, string name, CancellationToken ct = default)
    {
        var normalized = NormalizeName(name);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var library = await db.Libraries.FirstOrDefaultAsync(l => l.Id == id, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("That library no longer exists.");
        await EnsureUniqueNameAsync(db, normalized, excludeId: id, ct).ConfigureAwait(false);

        library.Name = normalized;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();

        return (await GetLibraryAsync(id, ct).ConfigureAwait(false)) ?? new LibrarySummary { Id = id, Name = normalized };
    }

    public async Task DeleteLibraryAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var library = await db.Libraries.FirstOrDefaultAsync(l => l.Id == id, ct).ConfigureAwait(false);
        if (library is null)
        {
            return;
        }

        // Only the index is removed. Folders, film files, NFOs and posters stay untouched.
        db.Libraries.Remove(library);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();
    }

    private static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new InvalidOperationException("Enter a library name.");
        }

        if (trimmed.Length > MaxNameLength)
        {
            throw new InvalidOperationException($"Library names can be at most {MaxNameLength} characters.");
        }

        return trimmed;
    }

    private static async Task EnsureUniqueNameAsync(
        MovieListingDbContext db,
        string name,
        Guid? excludeId,
        CancellationToken ct)
    {
        var names = await db.Libraries.AsNoTracking()
            .Where(l => excludeId == null || l.Id != excludeId)
            .Select(l => l.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (names.Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A library named \"{name}\" already exists.");
        }
    }
}
