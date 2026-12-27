namespace MovieListing.Core.Models;

public enum MetadataState
{
    NotFetched = 0,
    Matched = 1,
    NeedsReview = 2,
    Failed = 3,
    Conflict = 4
}

/// <summary>
/// US film and television advisory ratings as returned by OMDb, plus explicit unrated/unknown states.
/// </summary>
public enum ParentalRating
{
    Unknown = 0,
    G = 1,
    PG = 2,
    PG13 = 3,
    R = 4,
    NC17 = 5,
    TVY = 6,
    TVY7 = 7,
    TVG = 8,
    TVPG = 9,
    TV14 = 10,
    TVMA = 11,
    Unrated = 12
}

/// <summary>IMDb Parents Guide severity levels.</summary>
public enum ContentSeverity
{
    Unknown = 0,
    None = 1,
    Mild = 2,
    Moderate = 3,
    Severe = 4
}

public enum MovieSort
{
    Title = 0,
    YearDesc = 1,
    ImdbDesc = 2,
    AddedDesc = 3,
    RuntimeAsc = 4
}

public enum ConflictAction
{
    BackupAndReplace = 0,
    UseExisting = 1
}

public enum JobPhase
{
    Idle = 0,
    Scanning = 1,
    Fetching = 2,
    Finished = 3,
    Cancelled = 4,
    Failed = 5
}

public enum FetchOutcome
{
    Matched = 0,
    NeedsReview = 1,
    Failed = 2,
    Conflict = 3,
    Skipped = 4
}

/// <summary>The metadata providers that can be searched from Fix match or applied as a match.</summary>
public enum MetadataSource
{
    Omdb = 0,
    Tmdb = 1,
    FilmsLk = 2,
    Imdb = 3
}

/// <summary>Outcome of asking Windows to open a film's video file with its default player.</summary>
public enum VideoOpenResult
{
    Opened = 0,
    Missing = 1,
    Failed = 2
}

/// <summary>How the Play button on a film page plays the film.</summary>
public enum PlaybackMode
{
    InBrowser = 0,
    DefaultPlayer = 1
}
