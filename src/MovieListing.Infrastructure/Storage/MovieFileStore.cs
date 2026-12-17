using System.Security.Cryptography;
using System.Text.Json;
using MovieListing.Core.Models;
using MovieListing.Core.Services;

namespace MovieListing.Infrastructure.Storage;

public sealed class MovieFileStore : IMovieFileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public MovieSidecarState ReadState(string folderPath)
    {
        var path = GetStatePath(folderPath);
        if (!File.Exists(path))
        {
            return new MovieSidecarState();
        }

        try
        {
            var state = JsonSerializer.Deserialize<MovieSidecarState>(File.ReadAllText(path), JsonOptions) ?? new MovieSidecarState();
            state.OwnedFileHashes = new Dictionary<string, string>(state.OwnedFileHashes ?? [], StringComparer.OrdinalIgnoreCase);
            return state;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable manifest must never be treated as permission to overwrite files.
            return new MovieSidecarState();
        }
    }

    public void SaveState(string folderPath, MovieSidecarState state)
    {
        var stateDirectory = GetStateDirectory(folderPath);
        Directory.CreateDirectory(stateDirectory);
        state.SchemaVersion = MovieSidecarState.CurrentSchemaVersion;
        state.UpdatedUtc = DateTime.UtcNow;

        var target = Path.Combine(stateDirectory, FileConventions.AppStateFileName);
        var temp = Path.Combine(stateDirectory, $"{FileConventions.AppStateFileName}.tmp-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    public string GetExistingNfoPath(string folderPath)
    {
        // The canonical name is checked first. Pre-existing releases sometimes use another root .nfo.
        var canonical = Path.Combine(folderPath, FileConventions.MovieNfoFileName);
        if (File.Exists(canonical))
        {
            return canonical;
        }

        return EnumerateRootNfoFiles(folderPath).FirstOrDefault() ?? string.Empty;
    }

    public string? FindExistingPosterFileName(string folderPath) => ReadExistingPosterFileName(folderPath);

    public string? ReadExistingPosterFileName(string folderPath)
    {
        foreach (var name in FileConventions.PosterFileNames)
        {
            if (File.Exists(Path.Combine(folderPath, name)))
            {
                return name;
            }
        }

        return null;
    }

    public bool IsOwnedAndUnchanged(string folderPath, string fileName, MovieSidecarState state)
    {
        if (!state.OwnedFileHashes.TryGetValue(fileName, out var expectedHash))
        {
            return false;
        }

        var path = Path.Combine(folderPath, fileName);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            return string.Equals(ComputeHash(path), expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool HasUnownedFileConflict(string folderPath, MovieSidecarState state, bool ignoreKeptFlags, out string? conflictDescription)
    {
        var conflicts = new List<string>();

        var keepExistingNfo = !ignoreKeptFlags && state.NfoKeptExternal && !string.IsNullOrWhiteSpace(GetExistingNfoPath(folderPath));
        if (!keepExistingNfo)
        {
            foreach (var nfoPath in EnumerateRootNfoFiles(folderPath))
            {
                var name = Path.GetFileName(nfoPath);
                if (!IsOwnedAndUnchanged(folderPath, name, state))
                {
                    conflicts.Add(name);
                }
            }
        }

        var existingPoster = ReadExistingPosterFileName(folderPath);
        var keepExistingPoster = !ignoreKeptFlags && state.PosterKeptExternal && existingPoster is not null;
        if (!keepExistingPoster && existingPoster is not null && !IsOwnedAndUnchanged(folderPath, existingPoster, state))
        {
            conflicts.Add(existingPoster);
        }

        if (conflicts.Count > 0)
        {
            conflictDescription = string.Join(", ", conflicts.Distinct(StringComparer.OrdinalIgnoreCase));
            return true;
        }

        conflictDescription = null;
        return false;
    }

    public async Task WriteNfoAsync(string folderPath, MovieMetadata metadata, MovieSidecarState state, CancellationToken ct = default)
    {
        var stateDirectory = GetStateDirectory(folderPath);
        Directory.CreateDirectory(stateDirectory);

        var target = Path.Combine(folderPath, FileConventions.MovieNfoFileName);
        var bytes = NfoDocument.Write(metadata);
        await WriteBytesAtomicAsync(target, stateDirectory, bytes, ct).ConfigureAwait(false);

        state.OwnedFileHashes[FileConventions.MovieNfoFileName] = ComputeHash(bytes);
        state.NfoFileName = FileConventions.MovieNfoFileName;
        state.NfoKeptExternal = false;
    }

    public async Task WritePosterAsync(string folderPath, byte[] posterBytes, string extension, MovieSidecarState state, CancellationToken ct = default)
    {
        var stateDirectory = GetStateDirectory(folderPath);
        Directory.CreateDirectory(stateDirectory);

        var normalizedExtension = extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        var targetName = "poster" + normalizedExtension;

        if (!string.IsNullOrWhiteSpace(state.PosterFileName) &&
            !state.PosterFileName.Equals(targetName, StringComparison.OrdinalIgnoreCase) &&
            IsOwnedAndUnchanged(folderPath, state.PosterFileName, state))
        {
            RemoveOwnedFileIfPresent(folderPath, state.PosterFileName, state);
        }

        var target = Path.Combine(folderPath, targetName);
        await WriteBytesAtomicAsync(target, stateDirectory, posterBytes, ct).ConfigureAwait(false);

        RemoveOtherOwnedHashes(state, ".jpg", keep: targetName);
        RemoveOtherOwnedHashes(state, ".png", keep: targetName);
        state.OwnedFileHashes[targetName] = ComputeHash(posterBytes);
        state.PosterFileName = targetName;
        state.PosterKeptExternal = false;
    }

    public MovieMetadata? ReadExistingNfo(string folderPath)
    {
        var nfoPath = GetExistingNfoPath(folderPath);
        return string.IsNullOrEmpty(nfoPath) ? null : NfoDocument.ParseFile(nfoPath);
    }

    public string BackupConflictingFiles(string folderPath, MovieSidecarState state)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupsRoot = Path.Combine(GetStateDirectory(folderPath), FileConventions.BackupDirectoryName);
        var backupDirectory = Path.Combine(backupsRoot, stamp);
        var suffix = 2;
        while (Directory.Exists(backupDirectory))
        {
            backupDirectory = Path.Combine(backupsRoot, $"{stamp}-{suffix++}");
        }

        var candidates = new List<string>();
        candidates.AddRange(EnumerateRootNfoFiles(folderPath));
        foreach (var posterName in FileConventions.PosterFileNames)
        {
            var posterPath = Path.Combine(folderPath, posterName);
            if (File.Exists(posterPath))
            {
                candidates.Add(posterPath);
            }
        }

        var toMove = candidates
            .Where(path => !IsOwnedAndUnchanged(folderPath, Path.GetFileName(path), state))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (toMove.Count == 0)
        {
            state.NfoKeptExternal = false;
            state.PosterKeptExternal = false;
            return backupDirectory;
        }

        Directory.CreateDirectory(backupDirectory);
        foreach (var path in toMove)
        {
            var name = Path.GetFileName(path);
            File.Move(path, Path.Combine(backupDirectory, name));
            state.OwnedFileHashes.Remove(name);
        }

        state.NfoKeptExternal = false;
        state.PosterKeptExternal = false;
        if (!string.IsNullOrWhiteSpace(state.NfoFileName) && !File.Exists(Path.Combine(folderPath, state.NfoFileName)))
        {
            state.NfoFileName = null;
        }

        if (!string.IsNullOrWhiteSpace(state.PosterFileName) && !File.Exists(Path.Combine(folderPath, state.PosterFileName)))
        {
            state.PosterFileName = null;
        }

        return backupDirectory;
    }

    public void RemoveOwnedFileIfPresent(string folderPath, string fileName, MovieSidecarState state)
    {
        if (!state.OwnedFileHashes.ContainsKey(fileName))
        {
            return;
        }

        if (IsOwnedAndUnchanged(folderPath, fileName, state))
        {
            var path = Path.Combine(folderPath, fileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        state.OwnedFileHashes.Remove(fileName);
    }

    private static async Task WriteBytesAtomicAsync(string targetPath, string stateDirectory, byte[] bytes, CancellationToken ct)
    {
        var temp = Path.Combine(stateDirectory, $"{Path.GetFileName(targetPath)}.tmp-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
            File.Move(temp, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static void RemoveOtherOwnedHashes(MovieSidecarState state, string extension, string keep)
    {
        var keys = state.OwnedFileHashes.Keys
            .Where(k => k.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && !k.Equals(keep, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var key in keys)
        {
            state.OwnedFileHashes.Remove(key);
        }
    }

    private static IEnumerable<string> EnumerateRootNfoFiles(string folderPath)
    {
        if (!Directory.Exists(folderPath))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(folderPath, "*.nfo", SearchOption.TopDirectoryOnly)
                .OrderBy(p => Path.GetFileName(p).Equals(FileConventions.MovieNfoFileName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string ComputeHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string ComputeHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string GetStateDirectory(string folderPath) =>
        Path.Combine(folderPath, FileConventions.AppStateDirectoryName);

    private static string GetStatePath(string folderPath) =>
        Path.Combine(GetStateDirectory(folderPath), FileConventions.AppStateFileName);
}
