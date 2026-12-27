using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

public sealed class PlaylistService(
    IDbContextFactory<MovieListingDbContext> dbFactory,
    ILibraryChangeNotifier notifier) : IPlaylistService
{
    public const int MaxNameLength = 100;

    public async Task<IReadOnlyList<PlaylistSummary>> GetPlaylistsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await BuildSummariesAsync(db, ct).ConfigureAwait(false);
    }

    public async Task<PlaylistSummary?> GetPlaylistAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var summaries = await BuildSummariesAsync(db, ct).ConfigureAwait(false);
        return summaries.FirstOrDefault(p => p.Id == id);
    }

    public async Task<PlaylistSummary> CreatePlaylistAsync(string name, CancellationToken ct = default)
    {
        var normalized = NormalizeName(name);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await EnsureUniqueNameAsync(db, normalized, excludeId: null, ct).ConfigureAwait(false);

        var playlist = new Playlist
        {
            Id = Guid.NewGuid(),
            Name = normalized,
            CreatedUtc = DateTime.UtcNow
        };
        db.Playlists.Add(playlist);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();

        return new PlaylistSummary
        {
            Id = playlist.Id,
            Name = playlist.Name,
            MovieCount = 0,
            CreatedUtc = playlist.CreatedUtc
        };
    }

    public async Task<PlaylistSummary?> RenamePlaylistAsync(Guid id, string name, CancellationToken ct = default)
    {
        var normalized = NormalizeName(name);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var playlist = await db.Playlists.FirstOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false);
        if (playlist is null)
        {
            return null;
        }

        await EnsureUniqueNameAsync(db, normalized, excludeId: id, ct).ConfigureAwait(false);
        playlist.Name = normalized;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();

        var summaries = await BuildSummariesAsync(db, ct).ConfigureAwait(false);
        return summaries.FirstOrDefault(p => p.Id == id);
    }

    public async Task DeletePlaylistAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var playlist = await db.Playlists.FirstOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false);
        if (playlist is null)
        {
            return;
        }

        // Only the playlist and its membership rows are removed. Films, libraries and files stay untouched.
        db.Playlists.Remove(playlist);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();
    }

    public async Task<bool> AddMovieAsync(Guid playlistId, Guid movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (!await db.Playlists.AnyAsync(p => p.Id == playlistId, ct).ConfigureAwait(false))
        {
            return false;
        }

        var folderPath = await db.Movies.AsNoTracking()
            .Where(m => m.Id == movieId)
            .Select(m => m.FolderPath)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (folderPath is null)
        {
            return false;
        }

        var existingPaths = await db.PlaylistItems.AsNoTracking()
            .Where(i => i.PlaylistId == playlistId)
            .Select(i => i.FolderPath)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (existingPaths.Any(p => string.Equals(p, folderPath, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        db.PlaylistItems.Add(new PlaylistItem { PlaylistId = playlistId, FolderPath = folderPath });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();
        return true;
    }

    public async Task<bool> RemoveMovieAsync(Guid playlistId, Guid movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var folderPath = await db.Movies.AsNoTracking()
            .Where(m => m.Id == movieId)
            .Select(m => m.FolderPath)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (folderPath is null)
        {
            return false;
        }

        var items = await db.PlaylistItems
            .Where(i => i.PlaylistId == playlistId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var item = items.FirstOrDefault(i => string.Equals(i.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            return false;
        }

        db.PlaylistItems.Remove(item);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();
        return true;
    }

    public async Task<IReadOnlyList<Guid>> GetMoviePlaylistIdsAsync(Guid movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var folderPath = await db.Movies.AsNoTracking()
            .Where(m => m.Id == movieId)
            .Select(m => m.FolderPath)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (folderPath is null)
        {
            return [];
        }

        var items = await db.PlaylistItems.AsNoTracking()
            .Select(i => new { i.PlaylistId, i.FolderPath })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return items
            .Where(i => string.Equals(i.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
            .Select(i => i.PlaylistId)
            .Distinct()
            .ToList();
    }

    private static async Task<IReadOnlyList<PlaylistSummary>> BuildSummariesAsync(
        MovieListingDbContext db,
        CancellationToken ct)
    {
        var playlists = await db.Playlists.AsNoTracking()
            .OrderBy(p => p.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var items = await db.PlaylistItems.AsNoTracking()
            .Select(i => new { i.PlaylistId, i.FolderPath })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var indexedPaths = await db.Movies.AsNoTracking()
            .Select(m => m.FolderPath)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var indexed = new HashSet<string>(indexedPaths, StringComparer.OrdinalIgnoreCase);

        return playlists
            .Select(playlist => new PlaylistSummary
            {
                Id = playlist.Id,
                Name = playlist.Name,
                CreatedUtc = playlist.CreatedUtc,
                MovieCount = items.Count(item =>
                    item.PlaylistId == playlist.Id && indexed.Contains(item.FolderPath))
            })
            .ToList();
    }

    private static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new InvalidOperationException("Enter a playlist name.");
        }

        if (trimmed.Length > MaxNameLength)
        {
            throw new InvalidOperationException($"Playlist names can be at most {MaxNameLength} characters.");
        }

        return trimmed;
    }

    private static async Task EnsureUniqueNameAsync(
        MovieListingDbContext db,
        string name,
        Guid? excludeId,
        CancellationToken ct)
    {
        var names = await db.Playlists.AsNoTracking()
            .Where(p => excludeId == null || p.Id != excludeId)
            .Select(p => p.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (names.Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A playlist named \"{name}\" already exists.");
        }
    }
}
