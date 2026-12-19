using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MovieListing.Core.Models;
using MovieListing.Core.Parsing;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

/// <summary>Finds one feature film per folder, updates the index and restores records from app sidecars.</summary>
public sealed partial class LibraryScanner(
    IDbContextFactory<MovieListingDbContext> dbFactory,
    IMovieFileStore fileStore,
    ILogger<LibraryScanner> logger)
{
    private static readonly HashSet<string> VideoExtensions = new(FileConventions.VideoExtensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        FileConventions.AppStateDirectoryName,
        "$RECYCLE.BIN",
        "System Volume Information",
        ".git"
    };

    public async Task<ScanSummary> ScanAsync(Guid? libraryId = null, Action<string>? onFolder = null, CancellationToken ct = default)
    {
        var scanStarted = DateTime.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var folders = await db.LibraryFolders
            .Where(f => libraryId == null || f.LibraryId == libraryId)
            .OrderBy(f => f.Path)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (folders.Count == 0)
        {
            return new ScanSummary();
        }

        var allMovies = await db.Movies.Include(m => m.MovieGenres).ToListAsync(ct).ConfigureAwait(false);

        int found = 0, added = 0, updated = 0, removed = 0, imported = 0, foldersScanned = 0;

        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            onFolder?.Invoke(folder.Path);

            if (!Directory.Exists(folder.Path))
            {
                // An unavailable drive must not erase the index. Keep the previous records for this root.
                logger.LogWarning("Library folder {Folder} is not available; keeping its existing index entries.", folder.Path);
                continue;
            }

            foldersScanned++;
            var folderMovies = allMovies.Where(m => m.LibraryFolderId == folder.Id).ToList();
            var byPath = new Dictionary<string, Movie>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in folderMovies)
            {
                byPath[Path.TrimEndingDirectorySeparator(existing.FolderPath)] = existing;
            }

            var seen = new HashSet<Guid>();
            var discovered = await Task.Run(() => DiscoverMovieFolders(folder.Path, ct), ct).ConfigureAwait(false);

            foreach (var (movieFolder, videos) in discovered)
            {
                ct.ThrowIfCancellationRequested();
                var mainVideo = ChooseMainVideo(videos);
                if (mainVideo is null)
                {
                    continue;
                }

                var normalizedFolder = Path.TrimEndingDirectorySeparator(movieFolder);
                var folderName = Path.GetFileName(normalizedFolder);
                if (string.IsNullOrWhiteSpace(folderName))
                {
                    folderName = normalizedFolder;
                }

                var parsed = MovieNameParser.Parse(folderName, mainVideo.Name);

                if (byPath.TryGetValue(normalizedFolder, out var movie))
                {
                    movie.FolderName = folderName;
                    movie.VideoFilePath = mainVideo.FullName;
                    movie.VideoFileName = mainVideo.Name;
                    movie.VideoSizeBytes = mainVideo.Length;

                    // Folder and file names are only authoritative until metadata (or an imported NFO) is stored.
                    if (movie.MetadataFetchedUtc is null && movie.State != MetadataState.Conflict)
                    {
                        var changed = !string.Equals(movie.Title, parsed.Title, StringComparison.Ordinal) || movie.Year != parsed.Year;
                        movie.Title = parsed.Title;
                        movie.Year = parsed.Year;
                        if (changed && movie.State == MetadataState.NeedsReview)
                        {
                            movie.State = MetadataState.NotFetched;
                            movie.CandidatesJson = null;
                        }
                    }

                    ApplyNativeTitle(movie, folderName, mainVideo.Name);
                    movie.LastScannedUtc = scanStarted;
                    seen.Add(movie.Id);
                    updated++;
                }
                else
                {
                    movie = new Movie
                    {
                        Id = Guid.NewGuid(),
                        LibraryFolderId = folder.Id,
                        FolderPath = normalizedFolder,
                        FolderName = folderName,
                        VideoFilePath = mainVideo.FullName,
                        VideoFileName = mainVideo.Name,
                        VideoSizeBytes = mainVideo.Length,
                        Title = parsed.Title,
                        Year = parsed.Year,
                        State = MetadataState.NotFetched,
                        AddedUtc = scanStarted,
                        LastScannedUtc = scanStarted
                    };

                    TryImportSidecar(movie, scanStarted, ref imported);
                    ApplyNativeTitle(movie, folderName, mainVideo.Name);
                    db.Movies.Add(movie);
                    allMovies.Add(movie);
                    byPath[normalizedFolder] = movie;
                    seen.Add(movie.Id);
                    added++;
                }

                found++;
            }

            var missing = folderMovies.Where(m => !seen.Contains(m.Id)).ToList();
            if (missing.Count > 0)
            {
                db.Movies.RemoveRange(missing);
                removed += missing.Count;
            }

            folder.LastScanUtc = scanStarted;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return new ScanSummary
        {
            Found = found,
            Added = added,
            Updated = updated,
            Removed = removed,
            Imported = imported,
            FoldersScanned = foldersScanned
        };
    }

    private static void ApplyNativeTitle(Movie movie, string folderName, string videoFileName)
    {
        var nativeTitle = MovieTitleFormatter.ExtractSinhalaTitle(folderName, videoFileName);
        if (nativeTitle is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(movie.OriginalTitle) || !MovieTitleFormatter.ContainsSinhala(movie.OriginalTitle))
        {
            movie.OriginalTitle = nativeTitle;
        }
    }

    private void TryImportSidecar(Movie movie, DateTime now, ref int imported)
    {
        var manifestPath = Path.Combine(movie.FolderPath, FileConventions.AppStateDirectoryName, FileConventions.AppStateFileName);
        if (!File.Exists(manifestPath))
        {
            return;
        }

        var state = fileStore.ReadState(movie.FolderPath);
        var hasRecognizedState = state.Source is not null || state.NfoKeptExternal || state.PosterKeptExternal ||
                                 state.OwnedFileHashes.Count > 0;
        if (!hasRecognizedState)
        {
            return;
        }

        var existingNfo = fileStore.GetExistingNfoPath(movie.FolderPath);
        var existingPoster = fileStore.ReadExistingPosterFileName(movie.FolderPath);

        movie.NfoKeptExternal = state.NfoKeptExternal && !string.IsNullOrWhiteSpace(existingNfo);
        movie.PosterKeptExternal = state.PosterKeptExternal && existingPoster is not null;
        movie.PosterFileName = movie.PosterKeptExternal
            ? existingPoster
            : !string.IsNullOrWhiteSpace(state.PosterFileName) && File.Exists(Path.Combine(movie.FolderPath, state.PosterFileName))
                ? state.PosterFileName
                : null;

        if (string.IsNullOrWhiteSpace(existingNfo))
        {
            return;
        }

        var metadata = fileStore.ReadExistingNfo(movie.FolderPath);
        if (metadata is null)
        {
            return;
        }

        var source = string.IsNullOrWhiteSpace(state.Source) ? "Existing NFO" : state.Source;
        MovieMapper.Apply(movie, metadata, source);
        movie.ImdbId ??= state.ImdbId;
        if (string.IsNullOrWhiteSpace(movie.SourceId))
        {
            movie.SourceId = !string.IsNullOrWhiteSpace(state.SourceId)
                ? state.SourceId
                : MetadataSources.FromStoredName(source) == MetadataSource.Omdb
                    ? state.ImdbId ?? metadata.ImdbId
                    : metadata.TmdbId;
        }
        movie.State = MetadataState.Matched;
        movie.ErrorMessage = null;
        movie.NoticeMessage = null;
        movie.CandidatesJson = null;
        movie.MetadataFetchedUtc = state.MetadataFetchedUtc ?? now;
        movie.Source = source;
        imported++;
    }

    private static IEnumerable<(string Folder, List<FileInfo> Videos)> DiscoverMovieFolders(string root, CancellationToken ct)
    {
        var groups = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*", options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!VideoExtensions.Contains(Path.GetExtension(path)))
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, path);
            var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(s => IgnoredDirectories.Contains(s)))
            {
                continue;
            }

            FileInfo info;
            try
            {
                info = new FileInfo(path);
                if (!info.Exists || info.Length == 0 || info.DirectoryName is null)
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var folder = Path.TrimEndingDirectorySeparator(info.DirectoryName);
            if (!groups.TryGetValue(folder, out var list))
            {
                list = [];
                groups[folder] = list;
            }

            list.Add(info);
        }

        return groups.Select(pair => (pair.Key, pair.Value));
    }

    private static FileInfo? ChooseMainVideo(List<FileInfo> videos)
    {
        var candidates = videos.Where(v => !IsSample(v)).ToList();
        if (candidates.Count == 0)
        {
            candidates = videos;
        }

        return candidates.OrderByDescending(v => v.Length).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    private static bool IsSample(FileInfo video)
    {
        if (SampleRegex().IsMatch(video.Name))
        {
            return true;
        }

        var directoryName = video.Directory?.Name;
        return directoryName is not null &&
               (directoryName.Equals("sample", StringComparison.OrdinalIgnoreCase) ||
                directoryName.Equals("samples", StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"(^|[.\s_\-\[\(])sample([.\s_\]\)\-]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SampleRegex();
}
