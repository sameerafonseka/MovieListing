using MovieListing.Core.Models;

namespace MovieListing.Core.Services;

public interface ISettingsService
{
    string AppDataDirectory { get; }
    string DatabasePath { get; }
    string? DefaultLibraryPath { get; }

    Task<OmdbKeyState> GetOmdbKeyStateAsync(CancellationToken ct = default);
    Task<string?> GetOmdbApiKeyAsync(CancellationToken ct = default);
    Task SaveOmdbApiKeyAsync(string? apiKey, CancellationToken ct = default);
    Task<TmdbKeyState> GetTmdbKeyStateAsync(CancellationToken ct = default);
    Task<string?> GetTmdbCredentialAsync(CancellationToken ct = default);
    Task SaveTmdbCredentialAsync(string? credential, CancellationToken ct = default);
    Task<PlaybackMode> GetPlaybackModeAsync(CancellationToken ct = default);
    Task SavePlaybackModeAsync(PlaybackMode mode, CancellationToken ct = default);
}

public interface ILibraryService
{
    Task<IReadOnlyList<LibrarySummary>> GetLibrariesAsync(CancellationToken ct = default);
    Task<LibrarySummary?> GetLibraryAsync(Guid id, CancellationToken ct = default);
    Task<LibrarySummary> CreateLibraryAsync(string name, CancellationToken ct = default);
    Task<LibrarySummary> RenameLibraryAsync(Guid id, string name, CancellationToken ct = default);
    Task DeleteLibraryAsync(Guid id, CancellationToken ct = default);
}

/// <summary>Signals that libraries or their folders changed so open UI chrome can refresh.</summary>
public interface ILibraryChangeNotifier
{
    event Action? Changed;
    void Notify();
}

public interface ILibraryFolderService
{
    Task<IReadOnlyList<LibraryFolder>> GetFoldersAsync(Guid libraryId, CancellationToken ct = default);
    Task<LibraryFolder> AddFolderAsync(Guid libraryId, string path, CancellationToken ct = default);
    Task RemoveFolderAsync(Guid folderId, CancellationToken ct = default);
}

public interface IMovieCatalogService
{
    Task<MovieListResult> SearchAsync(MovieQuery query, CancellationToken ct = default);
    Task<Movie?> GetMovieAsync(Guid id, CancellationToken ct = default);
    Task<bool> RemoveMovieAsync(Guid id, CancellationToken ct = default);
    Task<LibraryStats> GetStatsAsync(Guid? libraryId = null, CancellationToken ct = default);
    Task<LibraryStats> GetStatsAsync(Guid? libraryId, Guid? playlistId, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetGenresAsync(Guid? libraryId = null, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetGenresAsync(Guid? libraryId, Guid? playlistId, CancellationToken ct = default);

    /// <summary>People matching <paramref name="term"/> (empty lists the most-credited people) inside the given scope.</summary>
    Task<IReadOnlyList<PersonSummary>> SearchPeopleAsync(string? term, Guid? libraryId = null, Guid? playlistId = null, int limit = 8, CancellationToken ct = default);

    /// <summary>A person with the number of distinct films they are credited on across every library, or null.</summary>
    Task<PersonSummary?> GetPersonAsync(Guid id, CancellationToken ct = default);

    /// <summary>A film's credits with their people, grouped by role order and cast billing order.</summary>
    Task<IReadOnlyList<MovieCredit>> GetMovieCreditsAsync(Guid movieId, CancellationToken ct = default);
}

public interface IPlaylistService
{
    Task<IReadOnlyList<PlaylistSummary>> GetPlaylistsAsync(CancellationToken ct = default);
    Task<PlaylistSummary?> GetPlaylistAsync(Guid id, CancellationToken ct = default);
    Task<PlaylistSummary> CreatePlaylistAsync(string name, CancellationToken ct = default);
    Task<PlaylistSummary?> RenamePlaylistAsync(Guid id, string name, CancellationToken ct = default);
    Task DeletePlaylistAsync(Guid id, CancellationToken ct = default);
    Task<bool> AddMovieAsync(Guid playlistId, Guid movieId, CancellationToken ct = default);
    Task<bool> RemoveMovieAsync(Guid playlistId, Guid movieId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetMoviePlaylistIdsAsync(Guid movieId, CancellationToken ct = default);
}

public interface IOmdbClient
{
    Task<IReadOnlyList<OmdbSearchItem>> SearchAsync(string apiKey, string title, int? year, CancellationToken ct = default);
    Task<OmdbMovie> GetByImdbIdAsync(string apiKey, string imdbId, CancellationToken ct = default);
    Task<OmdbTestResult> TestApiKeyAsync(string apiKey, CancellationToken ct = default);
}

public interface ITmdbClient
{
    Task<IReadOnlyList<TmdbSearchItem>> SearchAsync(string credential, string title, int? year, CancellationToken ct = default);
    Task<TmdbMovie> GetByTmdbIdAsync(string credential, string tmdbId, CancellationToken ct = default);
    Task<TmdbTestResult> TestCredentialAsync(string credential, CancellationToken ct = default);

    /// <summary>Resolves a TMDB movie ID from an IMDb ID (tt...) using TMDB's find endpoint, or null when unknown.</summary>
    Task<string?> FindMovieIdByImdbIdAsync(string credential, string imdbId, CancellationToken ct = default);

    /// <summary>Returns the best YouTube trailer URL for a TMDB movie ID, or null when TMDB has none.</summary>
    Task<string?> GetTrailerUrlAsync(string credential, string tmdbId, CancellationToken ct = default);
}

public interface IImdbParentsGuideClient
{
    Task<ParentsGuideRatings?> GetAsync(string imdbId, CancellationToken ct = default);
}

public interface IMovieMetadataService
{
    Task<MetadataApplyResult> FetchAsync(Guid movieId, bool force, string? imdbIdOverride = null, CancellationToken ct = default);
    Task<MetadataApplyResult> FetchAsync(Guid movieId, bool force, MetadataSource source, string sourceId, bool replaceExistingFiles = false, CancellationToken ct = default);

    /// <summary>
    /// Match a film from a source and optionally also match an IMDb ID or link. For a films.lk match the IMDb
    /// title supplies the poster when IMDb has one and is saved as the film's IMDb ID.
    /// </summary>
    Task<MetadataApplyResult> FetchAsync(Guid movieId, bool force, MetadataSource source, string sourceId, string? imdbId, bool replaceExistingFiles = false, CancellationToken ct = default);

    Task<IReadOnlyList<MovieCandidate>> SearchAsync(string query, int? year, MetadataSource source = MetadataSource.Omdb, CancellationToken ct = default);
    Task<MetadataApplyResult> ResolveConflictAsync(Guid movieId, ConflictAction action, CancellationToken ct = default);

    /// <summary>
    /// Returns the stored trailer URL, or looks it up on TMDB (by saved TMDB ID, saved IMDb ID, then title search)
    /// and saves it to the catalog row when found. Never rewrites files in the film folder.
    /// </summary>
    Task<TrailerLookupResult> GetTrailerAsync(Guid movieId, CancellationToken ct = default);
}

public interface ILibraryJobService
{
    LibraryJobSnapshot Current { get; }
    event Action? Changed;
    Task<bool> StartAsync(LibraryJobRequest request);
    void Cancel();
}

public interface IFileSystemService
{
    /// <summary>True when this host can open folders or hand a video file to a local player on its own desktop.</summary>
    bool SupportsLocalFileActions { get; }

    Task<FolderBrowseResult> BrowseAsync(string? path, CancellationToken ct = default);
    Task<bool> OpenFolderInExplorerAsync(string folderPath);

    /// <summary>Opens a film's video file with the default player for its file type.</summary>
    Task<VideoOpenResult> OpenVideoAsync(string videoFilePath);
}

/// <summary>Host-specific URL for poster images. The web host streams through a local endpoint; a hybrid host can use its own image route.</summary>
public interface IPosterUrlProvider
{
    string GetPosterUrl(Guid movieId, string posterFileName, DateTime? version);
}

/// <summary>Host-specific URL for streaming a film's video file to the in-app player.</summary>
public interface IVideoStreamUrlProvider
{
    string GetVideoStreamUrl(Guid movieId);
}
