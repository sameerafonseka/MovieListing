namespace MovieListing.Core.Models;

public sealed class Library
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public List<LibraryFolder> Folders { get; set; } = [];
}

public sealed class LibraryFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LibraryId { get; set; }
    public Library? Library { get; set; }
    public string Path { get; set; } = string.Empty;
    public DateTime AddedUtc { get; set; }
    public DateTime? LastScanUtc { get; set; }
    public List<Movie> Movies { get; set; } = [];
}

public sealed class Movie
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LibraryFolderId { get; set; }
    public LibraryFolder? LibraryFolder { get; set; }

    public string FolderPath { get; set; } = string.Empty;
    public string FolderName { get; set; } = string.Empty;
    public string VideoFilePath { get; set; } = string.Empty;
    public string VideoFileName { get; set; } = string.Empty;
    public long VideoSizeBytes { get; set; }

    public string Title { get; set; } = string.Empty;
    public string? OriginalTitle { get; set; }
    public int? Year { get; set; }
    public DateOnly? Premiered { get; set; }
    public int? RuntimeMinutes { get; set; }
    public string? Plot { get; set; }
    public string? Tagline { get; set; }
    public string? RatedRaw { get; set; }
    public ParentalRating ParentalRating { get; set; } = ParentalRating.Unknown;
    public string? Director { get; set; }
    public string? Writers { get; set; }
    public string? Actors { get; set; }
    public string? Language { get; set; }
    public string? Country { get; set; }
    public ContentSeverity SexNuditySeverity { get; set; } = ContentSeverity.Unknown;
    public ContentSeverity ViolenceSeverity { get; set; } = ContentSeverity.Unknown;
    public DateTime? ParentsGuideFetchedUtc { get; set; }
    public string? Awards { get; set; }
    public string? ImdbId { get; set; }
    public string? TmdbId { get; set; }
    public string? TrailerUrl { get; set; }
    public double? ImdbRating { get; set; }
    public int? ImdbVotes { get; set; }
    public string? PosterFileName { get; set; }

    public MetadataState State { get; set; } = MetadataState.NotFetched;
    public string? ErrorMessage { get; set; }
    public string? NoticeMessage { get; set; }
    public string? Source { get; set; }
    public string? SourceId { get; set; }
    public string? CandidatesJson { get; set; }
    public bool NfoKeptExternal { get; set; }
    public bool PosterKeptExternal { get; set; }
    public bool IsManualMatch { get; set; }

    public DateTime AddedUtc { get; set; }
    public DateTime LastScannedUtc { get; set; }
    public DateTime? MetadataFetchedUtc { get; set; }

    public List<MovieGenre> MovieGenres { get; set; } = [];
    public List<MovieCredit> MovieCredits { get; set; } = [];
}

public sealed class MovieGenre
{
    public Guid MovieId { get; set; }
    public string Name { get; set; } = string.Empty;
    public Movie? Movie { get; set; }
}

public sealed class Playlist
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public List<PlaylistItem> Items { get; set; } = [];
}

/// <summary>Membership is stored by film folder path so the same film is listed once even when indexed in several libraries.</summary>
public sealed class PlaylistItem
{
    public Guid PlaylistId { get; set; }
    public string FolderPath { get; set; } = string.Empty;
    public Playlist? Playlist { get; set; }
}
