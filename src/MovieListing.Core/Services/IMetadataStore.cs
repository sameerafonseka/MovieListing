using MovieListing.Core.Models;

namespace MovieListing.Core.Services;

/// <summary>Reads and writes the generic, media-server-friendly files inside a movie folder.</summary>
public interface IMovieFileStore
{
    MovieSidecarState ReadState(string folderPath);
    string GetExistingNfoPath(string folderPath);
    string? FindExistingPosterFileName(string folderPath);
    bool IsOwnedAndUnchanged(string folderPath, string fileName, MovieSidecarState state);
    bool HasUnownedFileConflict(string folderPath, MovieSidecarState state, bool ignoreKeptFlags, out string? conflictDescription);
    void SaveState(string folderPath, MovieSidecarState state);
    Task WriteNfoAsync(string folderPath, MovieMetadata metadata, MovieSidecarState state, CancellationToken ct = default);
    Task WritePosterAsync(string folderPath, byte[] posterBytes, string extension, MovieSidecarState state, CancellationToken ct = default);
    MovieMetadata? ReadExistingNfo(string folderPath);
    string? ReadExistingPosterFileName(string folderPath);
    /// <summary>Moves existing unowned NFO and poster files into .movievault/backups/&lt;timestamp&gt;/. Returns that backup folder.</summary>
    string BackupConflictingFiles(string folderPath, MovieSidecarState state);
    void RemoveOwnedFileIfPresent(string folderPath, string fileName, MovieSidecarState state);
}
