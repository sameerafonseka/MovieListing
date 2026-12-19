using System.Text.Json.Serialization;

namespace MovieListing.Core.Models;

/// <summary>
/// App-owned state stored at &lt;movie folder&gt;/.movievault/movie.json.
/// The movie facts themselves live in the portable movie.nfo; this file only records provenance,
/// ownership and other things that do not belong in a Kodi/Jellyfin/Plex NFO.
/// </summary>
public sealed class MovieSidecarState
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string? ImdbId { get; set; }
    public string? Source { get; set; }
    public string? SourceId { get; set; }
    public DateTime? MetadataFetchedUtc { get; set; }
    public DateTime? UpdatedUtc { get; set; }
    public string? NfoFileName { get; set; }
    public string? PosterFileName { get; set; }
    public bool NfoKeptExternal { get; set; }
    public bool PosterKeptExternal { get; set; }
    public bool IsManualMatch { get; set; }

    /// <summary>
    /// Relative file name to the SHA-256 hash of the content last written by MovieListing.
    /// A file missing from this map is never overwritten automatically.
    /// </summary>
    public Dictionary<string, string> OwnedFileHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class FileConventions
{
    public const string MovieNfoFileName = "movie.nfo";
    public const string AppStateDirectoryName = ".movievault";
    public const string AppStateFileName = "movie.json";
    public const string BackupDirectoryName = "backups";

    public static readonly string[] PosterFileNames = ["poster.jpg", "poster.png"];
    public static readonly string[] VideoExtensions = [".mp4", ".mkv", ".avi", ".m4v", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".ts"];
}
