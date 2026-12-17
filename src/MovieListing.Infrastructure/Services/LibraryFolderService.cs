using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

public sealed class LibraryFolderService(IDbContextFactory<MovieListingDbContext> dbFactory) : ILibraryFolderService
{
    public async Task<IReadOnlyList<LibraryFolder>> GetFoldersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.LibraryFolders.AsNoTracking()
            .OrderBy(f => f.Path)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<LibraryFolder> AddFolderAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Enter a folder path.");
        }

        string normalized;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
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
        var existing = await db.LibraryFolders.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

        foreach (var folder in existing)
        {
            var other = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Path));
            if (normalized.Equals(other, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("That folder is already in your library.");
            }

            if (IsInside(normalized, other))
            {
                throw new InvalidOperationException("That folder is already covered by another library folder.");
            }

            if (IsInside(other, normalized))
            {
                throw new InvalidOperationException("That folder contains an existing library folder. Remove the inner folder first.");
            }
        }

        var entity = new LibraryFolder
        {
            Id = Guid.NewGuid(),
            Path = normalized,
            AddedUtc = DateTime.UtcNow
        };
        db.LibraryFolders.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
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
    }

    private static bool IsInside(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(parent, candidate);
        return relative != "." &&
               !relative.StartsWith("..", StringComparison.Ordinal) &&
               !Path.IsPathRooted(relative);
    }
}
