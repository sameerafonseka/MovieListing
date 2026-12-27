namespace MovieListing.Core.Models;

public sealed record MovieQuery
{
    public Guid? LibraryId { get; init; }
    public Guid? PlaylistId { get; init; }
    public string? Search { get; init; }
    public double? MinImdbRating { get; init; }
    public IReadOnlyList<ParentalRating> ParentalRatings { get; init; } = [];
    public IReadOnlyList<ContentSeverity> SexNuditySeverities { get; init; } = [];
    public IReadOnlyList<ContentSeverity> ViolenceSeverities { get; init; } = [];
    public IReadOnlyList<string> Languages { get; init; } = [];
    public IReadOnlyList<string> Genres { get; init; } = [];
    public int? YearFrom { get; init; }
    public int? YearTo { get; init; }
    public int? MaxRuntimeMinutes { get; init; }
    public bool NeedsAttentionOnly { get; init; }

    /// <summary>A film must have a credit for every listed person (an empty list applies no people filter).</summary>
    public IReadOnlyList<Guid> PersonIds { get; init; } = [];

    /// <summary>When set, only credits in this role count for the people filter and the result set.</summary>
    public CreditRole? Role { get; init; }

    public MovieSort Sort { get; init; } = MovieSort.Title;
    public int Skip { get; init; }
    public int Take { get; init; } = 60;
}

public sealed record MovieListResult
{
    public IReadOnlyList<Movie> Items { get; init; } = [];
    public int TotalCount { get; init; }
    public int LibraryCount { get; init; }
    public bool HasMore => Skip + Items.Count < TotalCount;
    public int Skip { get; init; }
}

public sealed record LibraryStats
{
    public int TotalMovies { get; init; }
    public int Matched { get; init; }
    public int NotFetched { get; init; }
    public int NeedsReview { get; init; }
    public int Failed { get; init; }
    public int Conflicts { get; init; }
    public int NeedsAttention => TotalMovies - Matched;
    public int FolderCount { get; init; }
    public double? AverageImdb { get; init; }
    public DateTime? LastScanUtc { get; init; }
}

public sealed record LibrarySummary
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int FolderCount { get; init; }
    public int MovieCount { get; init; }
    public DateTime? LastScanUtc { get; init; }
}

public sealed record PlaylistSummary
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int MovieCount { get; init; }
    public DateTime CreatedUtc { get; init; }
}

public sealed record OmdbKeyState(bool HasKey, string? MaskedKey);

public sealed record FolderEntry(string Name, string FullPath);

public sealed record FolderBrowseResult
{
    public string? CurrentPath { get; init; }
    public string? ParentPath { get; init; }
    public IReadOnlyList<FolderEntry> Directories { get; init; } = [];
    public IReadOnlyList<string> Drives { get; init; } = [];
    public string? Error { get; init; }
}

public sealed record ScanSummary
{
    public int Found { get; init; }
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Removed { get; init; }
    public int Imported { get; init; }
    public int FoldersScanned { get; init; }
    public bool MetadataFetchRequested { get; init; }
    public bool MetadataSkippedNoKey { get; init; }
    public int MetadataAttempted { get; init; }
    public int Matched { get; init; }
    public int NeedsReview { get; init; }
    public int Conflicts { get; init; }
    public int Failed { get; init; }
    public int PostersSaved { get; init; }
    public int PosterFailures { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }
    public string? Note { get; init; }

    public string BuildMessage()
    {
        if (!string.IsNullOrWhiteSpace(Error))
        {
            return Error;
        }

        var parts = new List<string>();
        if (FoldersScanned > 0 || Found > 0)
        {
            parts.Add($"{Found} {(Found == 1 ? "film" : "films")} in the library");
        }

        if (MetadataSkippedNoKey)
        {
            parts.Add("add an OMDb API key to fetch details");
        }
        else if (MetadataFetchRequested)
        {
            parts.Add($"{Matched} updated");
            if (NeedsReview > 0) parts.Add(NeedsReview == 1 ? "1 needs a match" : $"{NeedsReview} need a match");
            if (Conflicts > 0) parts.Add(Conflicts == 1 ? "1 needs a file decision" : $"{Conflicts} need a file decision");
            if (Failed > 0) parts.Add(Failed == 1 ? "1 failed" : $"{Failed} failed");
        }

        if (Cancelled)
        {
            parts.Add("cancelled");
        }

        var message = parts.Count == 0 ? "Scan finished." : string.Join(" · ", parts);
        return string.IsNullOrWhiteSpace(Note) ? message : $"{message}. {Note}";
    }
}

public sealed class LibraryJobRequest
{
    public Guid? LibraryId { get; init; }
    public bool FetchMetadata { get; init; } = true;
    public bool ForceRefresh { get; init; }
    public IReadOnlyList<Guid>? MovieIds { get; init; }
}

public sealed record LibraryJobSnapshot
{
    public bool IsRunning { get; init; }
    public JobPhase Phase { get; init; } = JobPhase.Idle;
    public string Message { get; init; } = string.Empty;
    public string? CurrentTitle { get; init; }
    public int Completed { get; init; }
    public int Total { get; init; }
    public DateTime? StartedUtc { get; init; }
    public DateTime? FinishedUtc { get; init; }
    public ScanSummary? Summary { get; init; }
    public bool CanCancel { get; init; }

    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Completed / Total, 0, 1);
}
