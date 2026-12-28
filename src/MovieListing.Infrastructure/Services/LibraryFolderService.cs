using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

public sealed class LibraryFolderService(
    IDbContextFactory<MovieListingDbContext> dbFactory,
    ILibraryChangeNotifier notifier,
    PathMapper pathMapper) : ILibraryFolderService
{
    public async Task<IReadOnlyList<LibraryFolder>> GetFoldersAsync(Guid libraryId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.LibraryFolders.AsNoTracking()
            .Where(f => f.LibraryId == libraryId)
            .OrderBy(f => f.Path)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<LibraryFolder> AddFolderAsync(Guid libraryId, string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Enter a folder path.");
        }

        string normalized;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            // Accept both the local mounted path (/films/Movies) and the canonical catalog path (D:\Films\Movies).
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pathMapper.ToPhysical(expanded)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidOperationException("That path is not valid.");
        }

        if (!Directory.Exists(normalized))
        {
            throw new InvalidOperationException("That folder does not exist or is not available.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (!await db.Libraries.AnyAsync(l => l.Id == libraryId, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("That library no longer exists.");
        }

        var existing = await db.LibraryFolders.AsNoTracking()
            .Where(f => f.LibraryId == libraryId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (var folder in existing)
        {
            var other = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Path));
            if (normalized.Equals(other, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("That folder is already in this library.");
            }

            if (IsInside(normalized, other))
            {
                throw new InvalidOperationException("That folder is already covered by another folder in this library.");
            }

            if (IsInside(other, normalized))
            {
                throw new InvalidOperationException("That folder contains an existing folder in this library. Remove the inner folder first.");
            }
        }

        var entity = new LibraryFolder
        {
            Id = Guid.NewGuid(),
            LibraryId = libraryId,
            Path = normalized,
            AddedUtc = DateTime.UtcNow
        };
        db.LibraryFolders.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();
        return entity;
    }

    public async Task RemoveFolderAsync(Guid folderId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var folder = await db.LibraryFolders.FirstOrDefaultAsync(f => f.Id == folderId, ct).ConfigureAwait(false);
        if (folder is null)
        {
            return;
        }

        // Only the index is removed. Film files, NFOs, posters and manifests in the folder are untouched.
        db.LibraryFolders.Remove(folder);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        notifier.Notify();
    }

    private static bool IsInside(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(parent, candidate);
        return relative != "." &&
               !relative.StartsWith("..", StringComparison.Ordinal) &&
               !Path.IsPathRooted(relative);
    }
}
