using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Persistence;

namespace MovieListing.Infrastructure.Services;

/// <summary>Runs one library job at a time (scan and/or fetch) and publishes progress to any Blazor circuit.</summary>
public sealed class LibraryJobService(
    IServiceScopeFactory scopeFactory,
    ISettingsService settings,
    ILogger<LibraryJobService> logger) : ILibraryJobService
{
    private readonly object _sync = new();
    private LibraryJobSnapshot _current = new();
    private CancellationTokenSource? _cts;

    public LibraryJobSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event Action? Changed;

    public Task<bool> StartAsync(LibraryJobRequest request)
    {
        CancellationTokenSource cts;
        lock (_sync)
        {
            if (_current.IsRunning)
            {
                return Task.FromResult(false);
            }

            cts = new CancellationTokenSource();
            _cts = cts;
            _current = new LibraryJobSnapshot
            {
                IsRunning = true,
                Phase = request.MovieIds is null ? JobPhase.Scanning : JobPhase.Fetching,
                Message = request.MovieIds is null ? "Looking for films..." : "Preparing to fetch details...",
                StartedUtc = DateTime.UtcNow,
                CanCancel = true
            };
        }

        RaiseChanged();
        _ = Task.Run(() => RunAsync(request, cts));
        return Task.FromResult(true);
    }

    public void Cancel()
    {
        lock (_sync)
        {
            _cts?.Cancel();
        }
    }

    private async Task RunAsync(LibraryJobRequest request, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var started = DateTime.UtcNow;
        ScanSummary scan = new();
        var posterFailures = 0;

        try
        {
            if (request.MovieIds is null)
            {
                Update(s => s with
                {
                    Phase = JobPhase.Scanning,
                    Message = "Looking for films...",
                    CurrentTitle = null,
                    Completed = 0,
                    Total = 0,
                    CanCancel = true
                });

                using var scanScope = scopeFactory.CreateScope();
                var scanner = scanScope.ServiceProvider.GetRequiredService<LibraryScanner>();
                scan = await scanner.ScanAsync(request.LibraryId, folder =>
                {
                    Update(s => s with { Message = $"Scanning {folder}" });
                }, ct).ConfigureAwait(false);
            }

            if (request.FetchMetadata)
            {
                using var fetchScope = scopeFactory.CreateScope();
                var dbFactory = fetchScope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieListingDbContext>>();
                await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

                IQueryable<Movie> query = db.Movies.AsNoTracking();
                if (request.LibraryId is { } libraryId)
                {
                    query = query.Where(m => m.LibraryFolder!.LibraryId == libraryId);
                }

                if (request.MovieIds is { Count: > 0 } ids)
                {
                    query = query.Where(m => ids.Contains(m.Id));
                }
                else if (!request.ForceRefresh)
                {
                    // Include matched films whose IMDb Parents Guide has not been checked yet,
                    // and films left as conflicts by an earlier scan so they can be backed up and refreshed.
                    query = query.Where(m =>
                        m.State == MetadataState.NotFetched ||
                        m.State == MetadataState.Failed ||
                        m.State == MetadataState.Conflict ||
                        (m.State == MetadataState.Matched && m.ImdbId != null && m.ParentsGuideFetchedUtc == null));
                }

                var work = await query
                    .OrderBy(m => m.Title)
                    .Select(m => new { m.Id, m.Title, m.Source, m.SourceId })
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                var apiKey = await settings.GetOmdbApiKeyAsync(ct).ConfigureAwait(false);
                var needsOmdb = work.Any(item =>
                    MetadataSources.FromStoredName(item.Source) == MetadataSource.Omdb ||
                    string.IsNullOrWhiteSpace(item.SourceId));
                if (work.Count > 0 && needsOmdb && string.IsNullOrWhiteSpace(apiKey))
                {
                    scan = scan with { MetadataFetchRequested = true, MetadataSkippedNoKey = true };
                }
                else if (work.Count > 0)
                {
                    using var metadataScope = scopeFactory.CreateScope();
                    var metadataService = metadataScope.ServiceProvider.GetRequiredService<IMovieMetadataService>();
                    var force = request.ForceRefresh || request.MovieIds is not null;

                    Update(s => s with
                    {
                        Phase = JobPhase.Fetching,
                        Message = "Fetching details...",
                        CurrentTitle = work[0].Title,
                        Completed = 0,
                        Total = work.Count,
                        CanCancel = true
                    });

                    int matched = 0, needsReview = 0, conflicts = 0, failed = 0, completed = 0;
                    foreach (var item in work)
                    {
                        ct.ThrowIfCancellationRequested();
                        Update(s => s with
                        {
                            Phase = JobPhase.Fetching,
                            Message = $"Fetching details for {item.Title}...",
                            CurrentTitle = item.Title,
                            Completed = completed,
                            Total = work.Count,
                            CanCancel = true
                        });

                        MetadataApplyResult result;
                        try
                        {
                            result = await metadataService.FetchAsync(item.Id, force, null, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            logger.LogError(ex, "Unexpected failure while fetching details for {MovieId}.", item.Id);
                            result = MetadataApplyResult.Failed("Unexpected error while fetching details.");
                        }

                        switch (result.Outcome)
                        {
                            case FetchOutcome.Matched:
                                matched++;
                                if (result.Notice is not null &&
                                    (result.Notice.StartsWith("Poster not saved", StringComparison.Ordinal) ||
                                     result.Notice.StartsWith("OMDb has no poster", StringComparison.Ordinal)))
                                {
                                    posterFailures++;
                                }

                                break;
                            case FetchOutcome.NeedsReview:
                                needsReview++;
                                break;
                            case FetchOutcome.Conflict:
                                conflicts++;
                                break;
                            case FetchOutcome.Failed:
                                failed++;
                                break;
                        }

                        completed++;
                        Update(s => s with { Completed = completed, Total = work.Count });

                        if (result.AbortRemaining)
                        {
                            scan = scan with { Note = result.Message };
                            break;
                        }
                    }

                    scan = scan with
                    {
                        MetadataFetchRequested = true,
                        MetadataAttempted = completed,
                        Matched = matched,
                        NeedsReview = needsReview,
                        Conflicts = conflicts,
                        Failed = failed,
                        PosterFailures = posterFailures,
                        PostersSaved = Math.Max(0, matched - posterFailures)
                    };
                }
            }

            var summary = scan;
            Update(_ => new LibraryJobSnapshot
            {
                IsRunning = false,
                Phase = JobPhase.Finished,
                Message = summary.BuildMessage(),
                Completed = Math.Max(scan.MetadataAttempted, scan.Found),
                Total = Math.Max(scan.MetadataAttempted, scan.Found),
                StartedUtc = started,
                FinishedUtc = DateTime.UtcNow,
                Summary = summary,
                CanCancel = false
            });
        }
        catch (OperationCanceledException)
        {
            var summary = scan with { Cancelled = true };
            var message = summary.MetadataAttempted > 0 || summary.Found > 0 || summary.Matched > 0 || summary.NeedsReview > 0 || summary.Conflicts > 0 || summary.Failed > 0
                ? summary.BuildMessage()
                : "Scan cancelled.";
            Update(_ => new LibraryJobSnapshot
            {
                IsRunning = false,
                Phase = JobPhase.Cancelled,
                Message = message,
                StartedUtc = started,
                FinishedUtc = DateTime.UtcNow,
                Summary = summary,
                CanCancel = false
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Library job stopped unexpectedly.");
            var summary = scan with { Error = "The job stopped because of an unexpected error. Check the log and try again." };
            Update(_ => new LibraryJobSnapshot
            {
                IsRunning = false,
                Phase = JobPhase.Failed,
                Message = summary.Error!,
                StartedUtc = started,
                FinishedUtc = DateTime.UtcNow,
                Summary = summary,
                CanCancel = false
            });
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                }
            }

            cts.Dispose();
        }
    }

    private void Update(Func<LibraryJobSnapshot, LibraryJobSnapshot> change)
    {
        lock (_sync)
        {
            _current = change(_current);
        }

        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke();
}
