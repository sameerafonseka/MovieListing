namespace MovieListing.Core.Models;

using System.Text.Json.Serialization;

/// <summary>One search result returned by OMDb's ?s= endpoint.</summary>
public sealed record OmdbSearchItem(string Title, int? Year, string ImdbId, string? PosterUrl);

/// <summary>One search result returned by TMDB's search/movie endpoint.</summary>
public sealed record TmdbSearchItem(string TmdbId, string Title, string? OriginalTitle, int? Year, string? PosterUrl);

/// <summary>The subset of TMDB movie details that MovieListing stores.</summary>
public sealed record TmdbMovie
{
    public string TmdbId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? OriginalTitle { get; init; }
    public DateOnly? Released { get; init; }
    public int? RuntimeMinutes { get; init; }
    public string? RatedRaw { get; init; }
    public ParentalRating ParentalRating { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public string? Director { get; init; }
    public string? Writers { get; init; }
    public string? Actors { get; init; }
    public string? Plot { get; init; }
    public string? Language { get; init; }
    public string? Country { get; init; }
    public string? PosterUrl { get; init; }
    public string? ImdbId { get; init; }
    public string? Tagline { get; init; }
    public string? TrailerUrl { get; init; }
    public double? VoteAverage { get; init; }
    public int? VoteCount { get; init; }

    /// <summary>Full cast (in billing order, with characters) and mapped key crew from the TMDB credits block.</summary>
    public IReadOnlyList<PersonCredit> Credits { get; init; } = [];
}

/// <summary>The subset of OMDb movie details that MovieListing stores.</summary>
public sealed record OmdbMovie
{
    public string ImdbId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? OriginalTitle { get; init; }
    public string? Year { get; init; }
    public DateOnly? Released { get; init; }
    public int? RuntimeMinutes { get; init; }
    public string? RatedRaw { get; init; }
    public ParentalRating ParentalRating { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public string? Director { get; init; }
    public string? Writers { get; init; }
    public string? Actors { get; init; }
    public string? Plot { get; init; }
    public string? Language { get; init; }
    public string? Country { get; init; }
    public string? Awards { get; init; }
    public string? PosterUrl { get; init; }
    public double? ImdbRating { get; init; }
    public int? ImdbVotes { get; init; }
}

/// <summary>Movie facts mapped either from an OMDb response or from a pre-existing NFO file.</summary>
public sealed class MovieMetadata
{
    public string Title { get; set; } = string.Empty;
    public string? OriginalTitle { get; set; }
    public int? Year { get; set; }
    public DateOnly? Premiered { get; set; }
    public int? RuntimeMinutes { get; set; }
    public string? Plot { get; set; }
    public string? Tagline { get; set; }
    public string? RatedRaw { get; set; }
    public ParentalRating ParentalRating { get; set; } = ParentalRating.Unknown;
    public List<string> Genres { get; set; } = [];
    public string? Director { get; set; }
    public string? Writers { get; set; }
    public string? Actors { get; set; }
    public string? Language { get; set; }
    public string? Country { get; set; }
    public string? Awards { get; set; }
    public string? ImdbId { get; set; }
    public string? TmdbId { get; set; }
    public double? ImdbRating { get; set; }
    public int? ImdbVotes { get; set; }
    public string? PosterUrl { get; set; }
    public string? TrailerUrl { get; set; }

    /// <summary>Structured people credits. Empty when a source supplied only the name-list strings above.</summary>
    public IReadOnlyList<PersonCredit> Credits { get; set; } = [];
}

/// <summary>Result of looking up a film's trailer on demand (for films saved before trailers were stored).</summary>
public sealed record TrailerLookupResult(bool Found, string? TrailerUrl, string Message)
{
    public static TrailerLookupResult Available(string trailerUrl) =>
        new(true, trailerUrl, string.Empty);

    public static TrailerLookupResult Unavailable(string message) =>
        new(false, null, message);
}

/// <summary>The subset of IMDb title details MovieListing stores when OMDb has no record for the title.</summary>
public sealed record ImdbTitle
{
    public string ImdbId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? OriginalTitle { get; init; }
    public int? Year { get; init; }
    public int? RuntimeMinutes { get; init; }
    public string? PosterUrl { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public string? Director { get; init; }
    public string? Writers { get; init; }
    public string? Actors { get; init; }
    public string? Language { get; init; }
    public string? Country { get; init; }
    public double? Rating { get; init; }
    public int? Votes { get; init; }
}

/// <summary>IMDb Parents Guide severities for the two categories MovieListing tracks.</summary>
public sealed record ParentsGuideRatings(ContentSeverity SexNudity, ContentSeverity Violence);

/// <summary>
/// A selectable search result. OMDb results are keyed by IMDb ID, TMDB results by numeric TMDB ID,
/// and films.lk results by their film page path.
/// </summary>
public sealed record MovieCandidate(
    string? ImdbId,
    string Title,
    int? Year,
    string? PosterUrl,
    MetadataSource Source = MetadataSource.Omdb,
    string SourceId = "",
    string? OriginalTitle = null)
{
    [JsonIgnore]
    public string Key => string.IsNullOrWhiteSpace(SourceId) ? ImdbId ?? string.Empty : SourceId;
}

public sealed record OmdbTestResult(bool Success, string Message);

public sealed record TmdbTestResult(bool Success, string Message);

public sealed record TmdbKeyState(bool HasKey, string? MaskedKey);

public sealed class MetadataApplyResult
{
    public FetchOutcome Outcome { get; init; }
    public string Message { get; init; } = string.Empty;
    public string? Notice { get; init; }
    public int CandidateCount { get; init; }

    /// <summary>Names of existing files that need confirmation before a manual match can replace them.</summary>
    public IReadOnlyList<string> ConflictingFiles { get; init; } = [];

    /// <summary>True when the rest of the current job cannot succeed (invalid key, quota reached).</summary>
    public bool AbortRemaining { get; init; }

    public static MetadataApplyResult Matched(string message, string? notice = null) =>
        new() { Outcome = FetchOutcome.Matched, Message = message, Notice = notice };

    public static MetadataApplyResult NeedsReview(string message, int candidateCount) =>
        new() { Outcome = FetchOutcome.NeedsReview, Message = message, CandidateCount = candidateCount };

    public static MetadataApplyResult Failed(string message, bool abortRemaining = false) =>
        new() { Outcome = FetchOutcome.Failed, Message = message, AbortRemaining = abortRemaining };

    public static MetadataApplyResult Conflict(string message, IReadOnlyList<string>? conflictingFiles = null) =>
        new() { Outcome = FetchOutcome.Conflict, Message = message, ConflictingFiles = conflictingFiles ?? [] };

    public static MetadataApplyResult Skipped(string message) =>
        new() { Outcome = FetchOutcome.Skipped, Message = message };
}
