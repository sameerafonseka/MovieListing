using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Persistence;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Infrastructure.Services;

public sealed class MovieMetadataService(
    IDbContextFactory<MovieListingDbContext> dbFactory,
    IOmdbClient omdb,
    ITmdbClient tmdb,
    PosterDownloader posterDownloader,
    IFilmsLkPosterFinder filmsLkPosterFinder,
    IFilmsLkClient filmsLkClient,
    IImdbTitleFactsClient imdbTitleFacts,
    IImdbTitleClient imdbTitleClient,
    IImdbParentsGuideClient parentsGuideClient,
    IMovieFileStore fileStore,
    ISettingsService settings,
    ILogger<MovieMetadataService> logger) : IMovieMetadataService
{
    private const string ProviderName = MetadataSources.OmdbName;
    private const string ExistingNfoSource = MetadataSources.ExistingNfoName;

    private sealed record MatchSelection(MetadataSource Source, string SourceId);

    public async Task<IReadOnlyList<MovieCandidate>> SearchAsync(string query, int? year, MetadataSource source = MetadataSource.Omdb, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var trimmed = query.Trim();
        return source switch
        {
            MetadataSource.Tmdb => await SearchTmdbAsync(trimmed, year, ct).ConfigureAwait(false),
            MetadataSource.FilmsLk => await SearchFilmsLkAsync(trimmed, ct).ConfigureAwait(false),
            _ => await SearchOmdbAsync(trimmed, year, ct).ConfigureAwait(false)
        };
    }

    private async Task<IReadOnlyList<MovieCandidate>> SearchOmdbAsync(string trimmed, int? year, CancellationToken ct)
    {
        var apiKey = await settings.GetOmdbApiKeyAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Add an OMDb API key in Settings before searching.");
        }

        // An IMDb ID (tt...) or an IMDb title link goes straight to that exact film. The year field is ignored.
        if (ImdbReference.TryParseImdbId(trimmed, out var imdbId))
        {
            try
            {
                var direct = await omdb.GetByImdbIdAsync(apiKey, imdbId, ct).ConfigureAwait(false);
                return [new MovieCandidate(direct.ImdbId, direct.Title, ParseYear(direct.Year), direct.PosterUrl, MetadataSource.Omdb, direct.ImdbId)];
            }
            catch (OmdbException ex) when (ex.Kind == OmdbErrorKind.NotFound)
            {
                // OMDb does not know every IMDb title (new or unreleased films in particular),
                // so read whatever IMDb itself has for that ID.
                var imdbTitle = await imdbTitleClient.GetTitleAsync(imdbId, ct).ConfigureAwait(false);
                if (imdbTitle is null)
                {
                    return [];
                }

                return
                [
                    new MovieCandidate(
                        imdbTitle.ImdbId,
                        imdbTitle.Title,
                        imdbTitle.Year,
                        imdbTitle.PosterUrl,
                        MetadataSource.Imdb,
                        imdbTitle.ImdbId,
                        imdbTitle.OriginalTitle)
                ];
            }
        }

        if (LooksLikeInvalidImdbReference(trimmed))
        {
            throw new InvalidOperationException(
                "That IMDb reference isn't a valid film title. Use an ID like tt0133093 or a link like https://www.imdb.com/title/tt0133093/.");
        }

        IReadOnlyList<OmdbSearchItem> results;
        try
        {
            results = await omdb.SearchAsync(apiKey, trimmed, year, ct).ConfigureAwait(false);
        }
        catch (OmdbException ex) when (ex.Kind == OmdbErrorKind.NotFound)
        {
            results = [];
        }

        var candidates = results
            .Take(10)
            .Select(r => new MovieCandidate(r.ImdbId, r.Title, r.Year, r.PosterUrl, MetadataSource.Omdb, r.ImdbId))
            .ToList();

        return await EnrichPostersAsync(candidates, apiKey, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<MovieCandidate>> SearchTmdbAsync(string trimmed, int? year, CancellationToken ct)
    {
        var credential = await settings.GetTmdbCredentialAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(credential))
        {
            throw new InvalidOperationException("Add a TMDB API key or read access token in Settings before searching TMDB.");
        }

        // A TMDB movie ID or themoviedb.org movie link goes straight to that film.
        if (TmdbReference.TryParseMovieId(trimmed, out var tmdbId))
        {
            try
            {
                var detail = await tmdb.GetByTmdbIdAsync(credential, tmdbId, ct).ConfigureAwait(false);
                return
                [
                    new MovieCandidate(
                        detail.ImdbId,
                        detail.Title,
                        detail.Released?.Year,
                        detail.PosterUrl,
                        MetadataSource.Tmdb,
                        string.IsNullOrWhiteSpace(detail.TmdbId) ? tmdbId : detail.TmdbId,
                        detail.OriginalTitle)
                ];
            }
            catch (TmdbException ex) when (ex.Kind == TmdbErrorKind.NotFound)
            {
                return [];
            }
        }

        if (LooksLikeWebReference(trimmed) || trimmed.Contains("themoviedb.org", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "That link isn't a TMDB movie. Use a link like https://www.themoviedb.org/movie/550 or search by title.");
        }

        IReadOnlyList<TmdbSearchItem> results;
        try
        {
            results = await tmdb.SearchAsync(credential, trimmed, year, ct).ConfigureAwait(false);
        }
        catch (TmdbException ex) when (ex.Kind == TmdbErrorKind.NotFound)
        {
            results = [];
        }

        return results
            .Take(10)
            .Select(r => new MovieCandidate(null, r.Title, r.Year, r.PosterUrl, MetadataSource.Tmdb, r.TmdbId, r.OriginalTitle))
            .ToList();
    }

    private async Task<IReadOnlyList<MovieCandidate>> SearchFilmsLkAsync(string trimmed, CancellationToken ct)
    {
        // A films.lk film page link goes straight to that film page.
        if (FilmsLkReference.TryParsePagePath(trimmed, out var pagePath))
        {
            var detail = await filmsLkClient.GetMovieAsync(pagePath, ct).ConfigureAwait(false);
            if (detail is null)
            {
                throw new InvalidOperationException("films.lk could not load that film page. Check the link and try again.");
            }

            return
            [
                new MovieCandidate(
                    null,
                    detail.Title,
                    detail.Year,
                    detail.PosterUrl,
                    MetadataSource.FilmsLk,
                    !string.IsNullOrWhiteSpace(detail.PagePath) ? detail.PagePath! : pagePath,
                    detail.SinhalaTitle)
            ];
        }

        if (LooksLikeWebReference(trimmed) || trimmed.Contains("films.lk", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "That link isn't a films.lk film page. Use a link like https://www.films.lk/film-name.html or search by title.");
        }

        var results = await filmsLkClient.SearchAsync(trimmed, ct).ConfigureAwait(false);
        return results
            .Where(r => !string.IsNullOrWhiteSpace(r.PagePath))
            .Take(10)
            .Select(r => new MovieCandidate(null, r.Title, r.Year, r.PosterUrl, MetadataSource.FilmsLk, r.PagePath!, r.SinhalaTitle))
            .ToList();
    }

    private static bool LooksLikeWebReference(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("//", StringComparison.Ordinal) ||
        value.Contains("www.", StringComparison.OrdinalIgnoreCase);

    public Task<MetadataApplyResult> FetchAsync(Guid movieId, bool force, string? imdbIdOverride = null, CancellationToken ct = default)
    {
        var selection = string.IsNullOrWhiteSpace(imdbIdOverride)
            ? null
            : new MatchSelection(MetadataSource.Omdb, imdbIdOverride.Trim());
        return FetchInternalAsync(movieId, force, selection, imdbIdForMatch: null, replaceExistingFiles: false, ct);
    }

    public Task<MetadataApplyResult> FetchAsync(
        Guid movieId,
        bool force,
        MetadataSource source,
        string sourceId,
        bool replaceExistingFiles = false,
        CancellationToken ct = default) =>
        FetchInternalAsync(
            movieId,
            force,
            string.IsNullOrWhiteSpace(sourceId) ? null : new MatchSelection(source, sourceId.Trim()),
            imdbIdForMatch: null,
            replaceExistingFiles,
            ct);

    public Task<MetadataApplyResult> FetchAsync(
        Guid movieId,
        bool force,
        MetadataSource source,
        string sourceId,
        string? imdbId,
        bool replaceExistingFiles = false,
        CancellationToken ct = default) =>
        FetchInternalAsync(
            movieId,
            force,
            string.IsNullOrWhiteSpace(sourceId) ? null : new MatchSelection(source, sourceId.Trim()),
            imdbId,
            replaceExistingFiles,
            ct);

    private async Task<MetadataApplyResult> FetchInternalAsync(
        Guid movieId,
        bool force,
        MatchSelection? manualSelection,
        string? imdbIdForMatch,
        bool replaceExistingFiles,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var movie = await db.Movies
            .Include(m => m.MovieGenres)
            .FirstOrDefaultAsync(m => m.Id == movieId, ct)
            .ConfigureAwait(false);

        if (movie is null)
        {
            return MetadataApplyResult.Failed("This film is no longer in the library.");
        }

        string? requestedImdbId = null;
        if (!string.IsNullOrWhiteSpace(imdbIdForMatch))
        {
            if (!ImdbReference.TryParseImdbId(imdbIdForMatch, out var parsedImdbId))
            {
                return MetadataApplyResult.Failed(
                    "That IMDb link isn't a film title. Use an IMDb ID like tt0133093 or a link like https://www.imdb.com/title/tt0133093/.");
            }

            requestedImdbId = parsedImdbId;
        }

        var manual = manualSelection is not null;
        if (!force && !manual && movie.State == MetadataState.Matched)
        {
            if (!string.IsNullOrWhiteSpace(movie.ImdbId) && movie.ParentsGuideFetchedUtc is null)
            {
                return await FetchParentsGuideOnlyAsync(db, movie, ct).ConfigureAwait(false);
            }

            return MetadataApplyResult.Skipped("Metadata is already up to date.");
        }

        var state = fileStore.ReadState(movie.FolderPath);
        SyncStateWithDisk(movie, state);

        string? backupNotice = null;
        var hasUnownedFileConflict = fileStore.HasUnownedFileConflict(
            movie.FolderPath, state, ignoreKeptFlags: manual, out var conflictingFiles);
        if (hasUnownedFileConflict)
        {
            if (manual && !replaceExistingFiles)
            {
                return MetadataApplyResult.Conflict(
                    $"This folder already has {conflictingFiles}. Confirm to back up the existing files before replacing them.",
                    SplitConflictFiles(conflictingFiles));
            }

            try
            {
                var backupDirectory = fileStore.BackupConflictingFiles(movie.FolderPath, state);
                fileStore.SaveState(movie.FolderPath, state);
                backupNotice = $"Existing files were backed up to {Path.GetRelativePath(movie.FolderPath, backupDirectory)}.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not back up existing metadata files for {MovieId}.", movie.Id);
                return MetadataApplyResult.Failed("The existing files could not be backed up. Check that the film folder is writable and try again.");
            }
        }

        var existingNfo = fileStore.GetExistingNfoPath(movie.FolderPath);
        var keepExistingNfo = state.NfoKeptExternal && !string.IsNullOrWhiteSpace(existingNfo) && !manual;

        MetadataSource targetSource;
        string targetId;
        if (manual)
        {
            targetSource = manualSelection!.Source;
            targetId = manualSelection.SourceId;
        }
        else if (keepExistingNfo)
        {
            if (string.IsNullOrWhiteSpace(movie.ImdbId))
            {
                return MetadataApplyResult.Skipped("The existing NFO is being kept. There is no IMDb ID to fetch a poster with.");
            }

            targetSource = MetadataSource.Omdb;
            targetId = movie.ImdbId;
        }
        else if (TryGetStoredSourceTarget(movie, out var storedSource, out var storedId))
        {
            // A film matched from TMDB or films.lk refreshes from the same source instead of falling back to OMDb.
            targetSource = storedSource;
            targetId = storedId;
        }
        else if (!string.IsNullOrWhiteSpace(movie.ImdbId) && movie.MetadataFetchedUtc is not null)
        {
            // A film that was already matched is refreshed by its confirmed IMDb ID. Re-running the
            // title search on every refresh could turn a confirmed match back into an ambiguous one.
            targetSource = MetadataSource.Omdb;
            targetId = movie.ImdbId;
        }
        else
        {
            var apiKey = await settings.GetOmdbApiKeyAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return await FailAsync(db, movie, state, "Add an OMDb API key in Settings to fetch movie details.", abortRemaining: true, ct)
                    .ConfigureAwait(false);
            }

            IReadOnlyList<OmdbSearchItem> candidates;
            try
            {
                candidates = await SearchWithFallbackAsync(apiKey, movie.Title, movie.Year, ct).ConfigureAwait(false);
            }
            catch (OmdbException ex)
            {
                logger.LogWarning(ex, "OMDb title search failed for {MovieId} ({Title}).", movie.Id, movie.Title);
                return await FailAsync(db, movie, state, FriendlyMessage(ex), AbortRemaining(ex), ct).ConfigureAwait(false);
            }

            if (candidates.Count == 0)
            {
                var message = movie.Year is { } year
                    ? $"No OMDb match was found for \"{movie.Title}\" ({year}). Use Fix match to search OMDb, TMDB or films.lk."
                    : $"No OMDb match was found for \"{movie.Title}\". Use Fix match to search OMDb, TMDB or films.lk.";
                return await FailAsync(db, movie, state, message, abortRemaining: false, ct).ConfigureAwait(false);
            }

            var decision = MetadataMatcher.Decide(movie.Title, movie.Year, candidates);
            if (decision.Kind != MatchDecisionKind.AutoMatch || decision.Best is null)
            {
                var reviewCandidates = decision.RankedCandidates
                    .Take(8)
                    .Select(c => new MovieCandidate(c.Item.ImdbId, c.Item.Title, c.Item.Year, c.Item.PosterUrl, MetadataSource.Omdb, c.Item.ImdbId))
                    .ToList();
                reviewCandidates = (await EnrichPostersAsync(reviewCandidates, apiKey, ct).ConfigureAwait(false)).ToList();

                movie.State = MetadataState.NeedsReview;
                movie.ErrorMessage = null;
                movie.NoticeMessage = null;
                movie.CandidatesJson = CandidateList.Serialize(reviewCandidates);
                movie.NfoKeptExternal = state.NfoKeptExternal;
                movie.PosterKeptExternal = state.PosterKeptExternal;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);

                return MetadataApplyResult.NeedsReview(
                    $"{reviewCandidates.Count} possible OMDb {(reviewCandidates.Count == 1 ? "match" : "matches")} found. Pick the right film.",
                    reviewCandidates.Count);
            }

            targetSource = MetadataSource.Omdb;
            targetId = decision.Best.ImdbId;
        }

        MovieMetadata metadata;
        string sourceLabel;
        string sourceIdForState;
        string? posterUrl;
        string? languageForPoster;
        ParentsGuideRatings? parentsGuide = null;

        if (targetSource == MetadataSource.Omdb)
        {
            var apiKey = await settings.GetOmdbApiKeyAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return await FailAsync(db, movie, state, "Add an OMDb API key in Settings to fetch movie details.", abortRemaining: true, ct)
                    .ConfigureAwait(false);
            }

            OmdbMovie detail;
            try
            {
                detail = await omdb.GetByImdbIdAsync(apiKey, targetId, ct).ConfigureAwait(false);
            }
            catch (OmdbException ex)
            {
                logger.LogWarning(ex, "OMDb detail fetch failed for {MovieId} ({ImdbId}).", movie.Id, targetId);
                return await FailAsync(db, movie, state, FriendlyMessage(ex), AbortRemaining(ex), ct).ConfigureAwait(false);
            }

            // When an existing NFO is being kept, only the missing poster is fetched. Metadata facts stay owned by that NFO.
            if (keepExistingNfo)
            {
                return await FetchPosterOnlyAsync(db, movie, state, detail, apiKey, ct).ConfigureAwait(false);
            }

            metadata = Map(detail);
            // OMDb has no original-title field, so keep the Sinhala title from the folder name
            // for NFO writers and the bilingual display title.
            ApplyNativeSinhalaTitle(movie, metadata);
            sourceLabel = ProviderName;
            sourceIdForState = detail.ImdbId;
            posterUrl = detail.PosterUrl;
            languageForPoster = detail.Language;
            parentsGuide = await FetchParentsGuideSafeAsync(detail.ImdbId, ct).ConfigureAwait(false);
        }
        else if (targetSource == MetadataSource.Tmdb)
        {
            var credential = await settings.GetTmdbCredentialAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(credential))
            {
                return await FailAsync(
                    db, movie, state,
                    "Add a TMDB API key or read access token in Settings to fetch TMDB details.",
                    abortRemaining: false, ct).ConfigureAwait(false);
            }

            TmdbMovie detail;
            try
            {
                detail = await tmdb.GetByTmdbIdAsync(credential, targetId, ct).ConfigureAwait(false);
            }
            catch (TmdbException ex)
            {
                logger.LogWarning(ex, "TMDB detail fetch failed for {MovieId} ({TmdbId}).", movie.Id, targetId);
                return await FailAsync(db, movie, state, FriendlyTmdbMessage(ex), AbortRemaining(ex), ct).ConfigureAwait(false);
            }

            metadata = MapTmdb(detail);
            ApplyNativeSinhalaTitle(movie, metadata);
            sourceLabel = MetadataSources.TmdbName;
            sourceIdForState = detail.TmdbId;
            posterUrl = detail.PosterUrl;
            languageForPoster = detail.Language;
            if (!string.IsNullOrWhiteSpace(metadata.ImdbId))
            {
                parentsGuide = await FetchParentsGuideSafeAsync(metadata.ImdbId, ct).ConfigureAwait(false);
            }
        }
        else if (targetSource == MetadataSource.FilmsLk)
        {
            FilmsLkMovie? detail;
            try
            {
                detail = await filmsLkClient.GetMovieAsync(targetId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "films.lk detail fetch failed for {MovieId} ({PagePath}).", movie.Id, targetId);
                detail = null;
            }

            if (detail is null)
            {
                return await FailAsync(
                    db, movie, state,
                    "films.lk could not load that film page. Check the result in Fix match and try again.",
                    abortRemaining: false, ct).ConfigureAwait(false);
            }

            metadata = MapFilmsLk(detail);
            ApplyNativeSinhalaTitle(movie, metadata);
            sourceLabel = MetadataSources.FilmsLkName;
            sourceIdForState = !string.IsNullOrWhiteSpace(detail.PagePath) ? detail.PagePath! : targetId;
            posterUrl = detail.PosterUrl;
            languageForPoster = detail.Language;
        }
        else
        {
            ImdbTitle? detail;
            try
            {
                detail = await imdbTitleClient.GetTitleAsync(targetId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "IMDb detail fetch failed for {MovieId} ({ImdbId}).", movie.Id, targetId);
                detail = null;
            }

            if (detail is null)
            {
                return await FailAsync(
                    db, movie, state,
                    "IMDb could not load that title. Check the IMDb link and try again.",
                    abortRemaining: false, ct).ConfigureAwait(false);
            }

            metadata = MapImdb(detail);
            // IMDb has no release year for unreleased titles; keep the year read from the folder name.
            metadata.Year ??= movie.Year;
            ApplyNativeSinhalaTitle(movie, metadata);
            sourceLabel = MetadataSources.ImdbName;
            sourceIdForState = detail.ImdbId;
            posterUrl = detail.PosterUrl;
            languageForPoster = detail.Language;
            parentsGuide = await FetchParentsGuideSafeAsync(detail.ImdbId, ct).ConfigureAwait(false);
        }

        // An IMDb link supplied with the match, or the film's existing IMDb ID when re-matching films.lk
        // details, supplies the IMDb poster when IMDb has one while the details stay with the matched source.
        var existingImdbId = NormalizeImdbId(movie.ImdbId);
        var posterImdbId = requestedImdbId
            ?? (targetSource == MetadataSource.FilmsLk ? existingImdbId : null)
            ?? NormalizeImdbId(metadata.ImdbId);
        var preferImdbPoster = requestedImdbId is not null ||
                               (targetSource == MetadataSource.FilmsLk && existingImdbId is not null);
        if (!string.IsNullOrWhiteSpace(posterImdbId) && string.IsNullOrWhiteSpace(metadata.ImdbId))
        {
            metadata.ImdbId = posterImdbId;
        }

        // OMDb, IMDb and films.lk supply only name lists. Enrich those matches from TMDB by the film's
        // IMDb ID so credits gain characters, billing order and key crew, and the trailer is saved too.
        // TMDB matches already have all of it.
        if (targetSource != MetadataSource.Tmdb)
        {
            await EnrichFromTmdbAsync(metadata, movie, ct).ConfigureAwait(false);
        }

        // OMDb can return imdbRating "N/A" even when IMDb has a rating (for example "A Song for Imogene").
        // Fill the missing rating and vote count directly from IMDb when it has an IMDb ID.
        ImdbTitleFacts? imdbFacts = null;
        if (metadata.ImdbRating is null && !string.IsNullOrWhiteSpace(metadata.ImdbId))
        {
            imdbFacts = await FetchImdbFactsSafeAsync(metadata.ImdbId, ct).ConfigureAwait(false);
            if (imdbFacts is not null)
            {
                if (imdbFacts.Rating is > 0)
                {
                    metadata.ImdbRating = imdbFacts.Rating;
                }

                if (imdbFacts.Votes is > 0)
                {
                    metadata.ImdbVotes = imdbFacts.Votes;
                }
            }
        }

        var existingPoster = fileStore.ReadExistingPosterFileName(movie.FolderPath);
        var keepExistingPoster = state.PosterKeptExternal && existingPoster is not null;

        byte[]? posterBytes = null;
        string? posterExtension = null;
        string? notice = null;
        if (!keepExistingPoster)
        {
            var poster = await ResolvePosterAsync(
                movie, posterUrl, languageForPoster, sourceLabel, metadata.ImdbId, imdbFacts,
                preferImdbPoster ? posterImdbId : null, ct).ConfigureAwait(false);
            posterBytes = poster.Poster?.Bytes;
            posterExtension = poster.Poster?.Extension;
            notice = poster.Notice;
        }

        try
        {
            // Ensure the app state folder is writable before modifying any media-server files.
            fileStore.SaveState(movie.FolderPath, state);

            await fileStore.WriteNfoAsync(movie.FolderPath, metadata, state, ct).ConfigureAwait(false);
            state.ImdbId = metadata.ImdbId;
            state.Source = sourceLabel;
            state.SourceId = sourceIdForState;
            state.MetadataFetchedUtc = DateTime.UtcNow;
            state.IsManualMatch = manual;
            fileStore.SaveState(movie.FolderPath, state);

            if (posterBytes is not null && posterExtension is not null)
            {
                await fileStore.WritePosterAsync(movie.FolderPath, posterBytes, posterExtension, state, ct).ConfigureAwait(false);
                fileStore.SaveState(movie.FolderPath, state);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not write metadata files for {MovieId} in {Folder}.", movie.Id, movie.FolderPath);
            return await FailAsync(
                db, movie, state,
                "Could not save metadata files in the film folder. Check that the folder is writable and try again.",
                abortRemaining: false, ct).ConfigureAwait(false);
        }

        MovieMapper.Apply(movie, metadata, sourceLabel);
        await CreditStore.ApplyAsync(db, movie, metadata.Credits, ct).ConfigureAwait(false);
        movie.SourceId = sourceIdForState;
        movie.IsManualMatch = manual;
        if (parentsGuide is not null)
        {
            movie.SexNuditySeverity = parentsGuide.SexNudity;
            movie.ViolenceSeverity = parentsGuide.Violence;
            movie.ParentsGuideFetchedUtc = DateTime.UtcNow;
        }

        movie.State = MetadataState.Matched;
        movie.ErrorMessage = null;
        movie.NoticeMessage = notice ?? (keepExistingPoster ? "Existing poster.jpg was kept." : null);
        movie.CandidatesJson = null;
        movie.MetadataFetchedUtc = DateTime.UtcNow;
        movie.NfoKeptExternal = false;
        movie.PosterKeptExternal = keepExistingPoster;
        movie.PosterFileName = keepExistingPoster ? existingPoster : state.PosterFileName;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await CreditStore.RemoveOrphanPeopleAsync(db, ct).ConfigureAwait(false);

        return MetadataApplyResult.Matched(
            $"{movie.Title} updated from {sourceLabel}.",
            CombineNotices(backupNotice, movie.NoticeMessage));
    }

    private static IReadOnlyList<string> SplitConflictFiles(string? description) =>
        string.IsNullOrWhiteSpace(description)
            ? []
            : description.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool TryGetStoredSourceTarget(Movie movie, out MetadataSource source, out string sourceId)
    {
        source = MetadataSources.FromStoredName(movie.Source);
        sourceId = movie.SourceId?.Trim() ?? string.Empty;
        if (source == MetadataSource.Omdb || sourceId.Length == 0)
        {
            return false;
        }

        return true;
    }

    private static void ApplyNativeSinhalaTitle(Movie movie, MovieMetadata metadata)
    {
        // OMDb has no original-title field, so the Sinhala title from the folder name fills it in.
        // For sources that already provide a Sinhala original title, keep the provider's exact spelling.
        if (MovieTitleFormatter.ContainsSinhala(metadata.OriginalTitle))
        {
            return;
        }

        var sinhalaTitle = MovieTitleFormatter.ExtractSinhalaTitle(movie.FolderName, movie.VideoFileName);
        if (!string.IsNullOrWhiteSpace(sinhalaTitle))
        {
            metadata.OriginalTitle = sinhalaTitle;
        }
    }

    public async Task<MetadataApplyResult> ResolveConflictAsync(Guid movieId, ConflictAction action, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var movie = await db.Movies
            .Include(m => m.MovieGenres)
            .FirstOrDefaultAsync(m => m.Id == movieId, ct)
            .ConfigureAwait(false);

        if (movie is null)
        {
            return MetadataApplyResult.Failed("This film is no longer in the library.");
        }

        var state = fileStore.ReadState(movie.FolderPath);
        SyncStateWithDisk(movie, state);
        var apiKey = await settings.GetOmdbApiKeyAsync(ct).ConfigureAwait(false);
        var existingNfo = fileStore.GetExistingNfoPath(movie.FolderPath);
        var existingPoster = fileStore.ReadExistingPosterFileName(movie.FolderPath);

        if (action == ConflictAction.BackupAndReplace)
        {
            var replaceSource = TryGetStoredSourceTarget(movie, out var storedSource, out _)
                ? storedSource
                : MetadataSource.Omdb;
            if (replaceSource == MetadataSource.Omdb && string.IsNullOrWhiteSpace(apiKey))
            {
                return MetadataApplyResult.Failed("Add an OMDb API key in Settings before replacing existing files.", abortRemaining: true);
            }

            string backupDirectory;
            try
            {
                backupDirectory = fileStore.BackupConflictingFiles(movie.FolderPath, state);
                fileStore.SaveState(movie.FolderPath, state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not back up existing metadata files for {MovieId}.", movie.Id);
                return MetadataApplyResult.Failed("The existing files could not be backed up. Check that the film folder is writable and try again.");
            }

            var relativeBackup = Path.GetRelativePath(movie.FolderPath, backupDirectory);
            var result = await FetchAsync(movieId, force: true, imdbIdOverride: null, ct).ConfigureAwait(false);
            var backupNotice = $"Existing files were backed up to {relativeBackup}.";
            return result.Outcome == FetchOutcome.Matched
                ? MetadataApplyResult.Matched(result.Message, CombineNotices(backupNotice, result.Notice))
                : result;
        }

        // Keep existing files.
        if (!string.IsNullOrWhiteSpace(existingNfo))
        {
            var parsed = fileStore.ReadExistingNfo(movie.FolderPath);
            if (parsed is null)
            {
                return MetadataApplyResult.Failed(
                    "The existing movie.nfo could not be read. Choose Back up and replace to fetch fresh details from OMDb.");
            }

            state.NfoKeptExternal = true;
            state.NfoFileName = Path.GetFileName(existingNfo);
            state.ImdbId = parsed.ImdbId ?? state.ImdbId;
            state.Source = ExistingNfoSource;
            state.SourceId = parsed.ImdbId ?? parsed.TmdbId;
            state.MetadataFetchedUtc = DateTime.UtcNow;
            state.IsManualMatch = false;

            string? notice = null;
            if (existingPoster is not null)
            {
                state.PosterKeptExternal = true;
                state.PosterFileName = existingPoster;
            }
            else
            {
                state.PosterKeptExternal = false;
                state.PosterFileName = null;

                if (string.IsNullOrWhiteSpace(parsed.ImdbId))
                {
                    notice = "No poster was included and the existing NFO has no IMDb ID.";
                }
                else if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    try
                    {
                        var detail = await omdb.GetByImdbIdAsync(apiKey, parsed.ImdbId, ct).ConfigureAwait(false);
                        var resolved = await ResolvePosterAsync(
                            movie, detail.PosterUrl, detail.Language, MetadataSources.OmdbName, detail.ImdbId, null,
                            preferredImdbId: null, ct).ConfigureAwait(false);
                        notice = resolved.Notice;
                        if (resolved.Poster is not null)
                        {
                            await fileStore.WritePosterAsync(movie.FolderPath, resolved.Poster.Bytes, resolved.Poster.Extension, state, ct).ConfigureAwait(false);
                        }
                    }
                    catch (OmdbException ex)
                    {
                        notice = "Poster not downloaded: " + FriendlyMessage(ex);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        notice = "Metadata was imported, but the poster could not be saved. Check that the film folder is writable.";
                    }
                }
            }

            try
            {
                fileStore.SaveState(movie.FolderPath, state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not write the app state for {MovieId}.", movie.Id);
                return MetadataApplyResult.Failed("Could not save the folder's MovieListing state. Check that the film folder is writable and try again.");
            }

            MovieMapper.Apply(movie, parsed, ExistingNfoSource);
            await CreditStore.ApplyAsync(db, movie, parsed.Credits, ct).ConfigureAwait(false);
            movie.SourceId = parsed.ImdbId ?? parsed.TmdbId;
            movie.State = MetadataState.Matched;
            movie.ErrorMessage = null;
            movie.CandidatesJson = null;
            movie.NoticeMessage = notice;
            movie.MetadataFetchedUtc = DateTime.UtcNow;
            movie.NfoKeptExternal = true;
            movie.PosterKeptExternal = state.PosterKeptExternal;
            movie.PosterFileName = state.PosterFileName;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await CreditStore.RemoveOrphanPeopleAsync(db, ct).ConfigureAwait(false);

            return MetadataApplyResult.Matched(
                "Existing files kept. Movie details were imported from the existing NFO.",
                notice);
        }

        // Only an external poster was in the way. Keep it and fetch the NFO from OMDb.
        if (existingPoster is not null)
        {
            state.PosterKeptExternal = true;
            state.PosterFileName = existingPoster;
        }

        state.NfoKeptExternal = false;
        try
        {
            fileStore.SaveState(movie.FolderPath, state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not write the app state for {MovieId}.", movie.Id);
            return MetadataApplyResult.Failed("Could not save the folder's MovieListing state. Check that the film folder is writable and try again.");
        }

        var fetchResult = await FetchAsync(movieId, force: true, imdbIdOverride: null, ct).ConfigureAwait(false);
        if (fetchResult.Outcome == FetchOutcome.Matched && existingPoster is not null)
        {
            return MetadataApplyResult.Matched(fetchResult.Message, CombineNotices("Existing poster.jpg was kept.", fetchResult.Notice));
        }

        return fetchResult;
    }

    public async Task<TrailerLookupResult> GetTrailerAsync(Guid movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == movieId, ct).ConfigureAwait(false);
        if (movie is null)
        {
            return TrailerLookupResult.Unavailable("This film is no longer in the library.");
        }

        if (!string.IsNullOrWhiteSpace(movie.TrailerUrl))
        {
            return TrailerLookupResult.Available(movie.TrailerUrl);
        }

        string? credential;
        try
        {
            credential = await settings.GetTmdbCredentialAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read the TMDB credential while looking up a trailer for {MovieId}.", movieId);
            credential = null;
        }

        if (string.IsNullOrWhiteSpace(credential))
        {
            return TrailerLookupResult.Unavailable("Add a TMDB API key or read access token in Settings to look up trailers.");
        }

        try
        {
            var tmdbId = ResolveStoredTmdbId(movie);
            if (tmdbId is null && ImdbReference.TryParseImdbId(movie.ImdbId, out var imdbId))
            {
                tmdbId = await tmdb.FindMovieIdByImdbIdAsync(credential, imdbId, ct).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(tmdbId))
            {
                var results = await tmdb.SearchAsync(credential, movie.Title, movie.Year, ct).ConfigureAwait(false);
                tmdbId = results.FirstOrDefault()?.TmdbId;
            }

            if (string.IsNullOrWhiteSpace(tmdbId))
            {
                return TrailerLookupResult.Unavailable("No TMDB match was found for this film.");
            }

            var trailerUrl = await tmdb.GetTrailerUrlAsync(credential, tmdbId, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(trailerUrl))
            {
                return TrailerLookupResult.Unavailable("TMDB has no trailer for this film.");
            }

            await db.Movies
                .Where(m => m.Id == movieId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(m => m.TmdbId, tmdbId)
                    .SetProperty(m => m.TrailerUrl, trailerUrl), ct)
                .ConfigureAwait(false);
            return TrailerLookupResult.Available(trailerUrl);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TmdbException ex)
        {
            logger.LogWarning(ex, "TMDB trailer lookup failed for {MovieId}.", movieId);
            return TrailerLookupResult.Unavailable(FriendlyTmdbMessage(ex));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "TMDB trailer lookup failed for {MovieId}.", movieId);
            return TrailerLookupResult.Unavailable("The trailer could not be looked up right now.");
        }
    }

    private static string? ResolveStoredTmdbId(Movie movie)
    {
        if (TmdbReference.TryParseMovieId(movie.TmdbId, out var stored))
        {
            return stored;
        }

        return MetadataSources.FromStoredName(movie.Source) == MetadataSource.Tmdb &&
               TmdbReference.TryParseMovieId(movie.SourceId, out var sourceId)
            ? sourceId
            : null;
    }

    /// <summary>
    /// Merges TMDB's richer metadata (full credits with characters and billing order, key crew, tagline,
    /// trailer and TMDB ID) into a match made from another source, resolving TMDB by the film's IMDb ID.
    /// Missing keys and TMDB failures are logged and ignored so the primary match still succeeds.
    /// </summary>
    private async Task EnrichFromTmdbAsync(MovieMetadata metadata, Movie movie, CancellationToken ct)
    {
        if (!ImdbReference.TryParseImdbId(metadata.ImdbId, out var imdbId))
        {
            return;
        }

        try
        {
            var credential = await settings.GetTmdbCredentialAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(credential))
            {
                return;
            }

            var tmdbId = await tmdb.FindMovieIdByImdbIdAsync(credential, imdbId, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(tmdbId))
            {
                return;
            }

            var detail = await tmdb.GetByTmdbIdAsync(credential, tmdbId, ct).ConfigureAwait(false);
            MergeTmdbMetadata(metadata, detail);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "TMDB enrichment failed for {MovieId} ({ImdbId}).", movie.Id, imdbId);
        }
    }

    private static void MergeTmdbMetadata(MovieMetadata metadata, TmdbMovie tmdb)
    {
        if (!string.IsNullOrWhiteSpace(tmdb.TrailerUrl))
        {
            metadata.TrailerUrl = tmdb.TrailerUrl.Trim();
        }

        if (!string.IsNullOrWhiteSpace(tmdb.TmdbId))
        {
            metadata.TmdbId = tmdb.TmdbId.Trim();
        }

        metadata.RuntimeMinutes ??= tmdb.RuntimeMinutes;
        metadata.Premiered ??= tmdb.Released;
        metadata.Year ??= tmdb.Released?.Year;

        if (string.IsNullOrWhiteSpace(metadata.Tagline)) metadata.Tagline = CleanOptional(tmdb.Tagline);
        if (string.IsNullOrWhiteSpace(metadata.Plot)) metadata.Plot = CleanOptional(tmdb.Plot);
        if (string.IsNullOrWhiteSpace(metadata.OriginalTitle)) metadata.OriginalTitle = CleanOptional(tmdb.OriginalTitle);
        if (string.IsNullOrWhiteSpace(metadata.Language)) metadata.Language = CleanOptional(tmdb.Language);
        if (string.IsNullOrWhiteSpace(metadata.Country)) metadata.Country = CleanOptional(tmdb.Country);

        if (string.IsNullOrWhiteSpace(metadata.RatedRaw))
        {
            metadata.RatedRaw = CleanOptional(tmdb.RatedRaw);
        }

        if (metadata.ParentalRating == ParentalRating.Unknown)
        {
            metadata.ParentalRating = tmdb.ParentalRating;
        }

        if (metadata.Genres.Count == 0 && tmdb.Genres.Count > 0)
        {
            metadata.Genres = tmdb.Genres.ToList();
        }

        // TMDB credits carry characters, billing order and extra crew. OMDb's name-only credits are
        // merged in afterwards so anyone TMDB omitted is still credited. OMDb-only actors get no billing
        // order so they sort after TMDB's billed cast instead of jumping to the top.
        if (tmdb.Credits.Count > 0)
        {
            var merged = new List<PersonCredit>(tmdb.Credits);
            var hasPrimaryActors = merged.Any(c => c.Role == CreditRole.Actor);
            foreach (var credit in metadata.Credits)
            {
                var incoming = credit.Role == CreditRole.Actor && hasPrimaryActors
                    ? credit with { Order = null }
                    : credit;
                PersonNames.Merge(merged, incoming);
            }

            metadata.Credits = merged;
        }
    }

    private static string? CleanOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<MetadataApplyResult> FetchPosterOnlyAsync(
        Persistence.MovieListingDbContext db,
        Movie movie,
        MovieSidecarState state,
        OmdbMovie detail,
        string apiKey,
        CancellationToken ct)
    {
        _ = apiKey;
        var existingPoster = fileStore.ReadExistingPosterFileName(movie.FolderPath);
        if (state.PosterKeptExternal && existingPoster is not null)
        {
            movie.State = MetadataState.Matched;
            movie.ErrorMessage = null;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return MetadataApplyResult.Matched("Existing NFO and poster kept.", null);
        }

        var resolved = await ResolvePosterAsync(
            movie, detail.PosterUrl, detail.Language, MetadataSources.OmdbName, detail.ImdbId, null,
            preferredImdbId: null, ct).ConfigureAwait(false);
        var notice = resolved.Notice;
        if (resolved.Poster is not null)
        {
            try
            {
                await fileStore.WritePosterAsync(movie.FolderPath, resolved.Poster.Bytes, resolved.Poster.Extension, state, ct).ConfigureAwait(false);
                fileStore.SaveState(movie.FolderPath, state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notice = "The poster could not be saved. Check that the film folder is writable.";
            }
        }

        movie.State = MetadataState.Matched;
        movie.ErrorMessage = null;
        movie.NoticeMessage = notice;
        movie.NfoKeptExternal = true;
        movie.PosterKeptExternal = false;
        movie.PosterFileName = state.PosterFileName;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return MetadataApplyResult.Matched("Existing NFO kept. Poster checked.", notice);
    }

    /// <summary>
    /// Backfills IMDb Parents Guide severities for films that were matched before guide data existed.
    /// </summary>
    private async Task<MetadataApplyResult> FetchParentsGuideOnlyAsync(
        Persistence.MovieListingDbContext db,
        Movie movie,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(movie.ImdbId))
        {
            return MetadataApplyResult.Skipped("No IMDb ID is available for the Parents Guide.");
        }

        var guide = await FetchParentsGuideSafeAsync(movie.ImdbId, ct).ConfigureAwait(false);
        if (guide is null)
        {
            return MetadataApplyResult.Skipped("IMDb Parents Guide is unavailable right now.");
        }

        movie.SexNuditySeverity = guide.SexNudity;
        movie.ViolenceSeverity = guide.Violence;
        movie.ParentsGuideFetchedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return MetadataApplyResult.Matched($"{movie.Title} updated with IMDb Parents Guide.", null);
    }

    private async Task<ParentsGuideRatings?> FetchParentsGuideSafeAsync(string imdbId, CancellationToken ct)
    {
        try
        {
            return await parentsGuideClient.GetAsync(imdbId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IMDb Parents Guide lookup failed for {ImdbId}.", imdbId);
            return null;
        }
    }

    private async Task<ImdbTitleFacts?> FetchImdbFactsSafeAsync(string imdbId, CancellationToken ct)
    {
        try
        {
            return await imdbTitleFacts.GetAsync(imdbId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IMDb title facts lookup failed for {ImdbId}.", imdbId);
            return null;
        }
    }

    /// <summary>
    /// Downloads the poster. When <paramref name="preferredImdbId"/> is set (an IMDb link matched with the film,
    /// or the film's saved IMDb ID when re-matching films.lk details) the IMDb poster is tried first and the match
    /// source's poster is the fallback. Otherwise the primary poster is tried first, falling back to IMDb when it
    /// is missing or fails, and then to films.lk for Sinhala films without a usable IMDb poster.
    /// </summary>
    private async Task<(DownloadedPoster? Poster, string? Notice)> ResolvePosterAsync(
        Movie movie,
        string? primaryPosterUrl,
        string? language,
        string sourceLabel,
        string? imdbId,
        ImdbTitleFacts? imdbFacts,
        string? preferredImdbId,
        CancellationToken ct)
    {
        string? preferredNotice = null;
        if (!string.IsNullOrWhiteSpace(preferredImdbId))
        {
            var reusableFacts = string.Equals(preferredImdbId, imdbId, StringComparison.OrdinalIgnoreCase) ? imdbFacts : null;
            var imdbPosterUrl = await ResolveImdbPosterUrlAsync(preferredImdbId, reusableFacts, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(imdbPosterUrl))
            {
                preferredNotice = "IMDb has no poster for that title.";
            }
            else
            {
                try
                {
                    var downloaded = await posterDownloader.DownloadAsync(imdbPosterUrl, ct).ConfigureAwait(false);
                    return (downloaded, $"Poster saved from IMDb. Details are from {sourceLabel}.");
                }
                catch (PosterDownloadException ex)
                {
                    logger.LogWarning(ex, "IMDb poster download failed for {MovieId}.", movie.Id);
                    preferredNotice = "The IMDb poster could not be downloaded.";
                }
            }
        }

        string? primaryNotice;
        if (string.IsNullOrWhiteSpace(primaryPosterUrl))
        {
            primaryNotice = sourceLabel == MetadataSources.OmdbName
                ? "OMDb has no poster for this title."
                : $"{sourceLabel} has no poster for this title.";
        }
        else
        {
            try
            {
                var downloaded = await posterDownloader.DownloadAsync(primaryPosterUrl, ct).ConfigureAwait(false);
                var fallbackNotice = preferredNotice is null
                    ? null
                    : $"{preferredNotice} The {sourceLabel} poster was saved instead.";
                return (downloaded, fallbackNotice);
            }
            catch (PosterDownloadException ex)
            {
                primaryNotice = "Poster not saved: " + ex.Message;
                logger.LogWarning(ex, "Poster download failed for {MovieId}.", movie.Id);
            }
        }

        if (!string.IsNullOrWhiteSpace(imdbId) &&
            !string.Equals(imdbId, preferredImdbId, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var facts = imdbFacts ?? await FetchImdbFactsSafeAsync(imdbId, ct).ConfigureAwait(false);
                var imdbPosterUrl = facts?.PosterUrl;
                if (!string.IsNullOrWhiteSpace(imdbPosterUrl) &&
                    !string.Equals(imdbPosterUrl, primaryPosterUrl, StringComparison.OrdinalIgnoreCase))
                {
                    var downloaded = await posterDownloader.DownloadAsync(imdbPosterUrl, ct).ConfigureAwait(false);
                    var imdbNotice = sourceLabel == MetadataSources.OmdbName
                        ? "Poster saved from IMDb. OMDb's poster URL was missing or did not load."
                        : $"Poster saved from IMDb. {sourceLabel}'s poster URL was missing or did not load.";
                    return (downloaded, imdbNotice);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (PosterDownloadException ex)
            {
                logger.LogWarning(ex, "IMDb poster download failed for {MovieId}.", movie.Id);
            }
        }

        if (sourceLabel != MetadataSources.FilmsLkName &&
            (MovieTitleFormatter.IsSinhala(movie) || MovieTitleFormatter.IsSinhalaLanguage(language)))
        {
            try
            {
                var sinhalaTitle = MovieTitleFormatter.GetSinhalaTitle(movie)
                    ?? MovieTitleFormatter.ExtractSinhalaTitle(movie.FolderName, movie.VideoFileName);
                var posterUrl = await filmsLkPosterFinder
                    .FindPosterUrlAsync(movie.Title, sinhalaTitle, movie.Year, ct)
                    .ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(posterUrl))
                {
                    var downloaded = await posterDownloader.DownloadAsync(posterUrl, ct).ConfigureAwait(false);
                    var fallbackMessage = sourceLabel == MetadataSources.OmdbName
                        ? "Poster saved from films.lk. OMDb had no usable poster."
                        : $"Poster saved from films.lk. {sourceLabel} had no usable poster.";
                    return (downloaded, fallbackMessage);
                }
            }
            catch (PosterDownloadException ex)
            {
                logger.LogWarning(ex, "films.lk poster download failed for {MovieId}.", movie.Id);
            }
        }

        return (null, CombineNotices(preferredNotice, primaryNotice));
    }

    /// <summary>Resolves the poster URL of an IMDb title, trying its title facts first and then its title record.</summary>
    private async Task<string?> ResolveImdbPosterUrlAsync(string imdbId, ImdbTitleFacts? reusableFacts, CancellationToken ct)
    {
        var facts = reusableFacts ?? await FetchImdbFactsSafeAsync(imdbId, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(facts?.PosterUrl))
        {
            return facts.PosterUrl;
        }

        try
        {
            var title = await imdbTitleClient.GetTitleAsync(imdbId, ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(title?.PosterUrl) ? null : title.PosterUrl;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IMDb title lookup failed for {ImdbId}.", imdbId);
            return null;
        }
    }

    private static string? NormalizeImdbId(string? value) =>
        ImdbReference.TryParseImdbId(value, out var imdbId) ? imdbId : null;

    /// <summary>
    /// OMDb's short search records sometimes omit the poster even when the full title record has one.
    /// Fill those gaps with a detail lookup so match results and review cards can show actual artwork.
    /// </summary>
    private async Task<IReadOnlyList<MovieCandidate>> EnrichPostersAsync(IReadOnlyList<MovieCandidate> candidates, string apiKey, CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return candidates;
        }

        var enriched = new List<MovieCandidate>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = candidates[i];
            if (!string.IsNullOrWhiteSpace(candidate.PosterUrl))
            {
                enriched.Add(candidate);
                continue;
            }

            try
            {
                var detail = await omdb.GetByImdbIdAsync(apiKey, candidate.ImdbId!, ct).ConfigureAwait(false);
                var resolvedId = string.IsNullOrWhiteSpace(detail.ImdbId) ? candidate.ImdbId : detail.ImdbId;
                enriched.Add(candidate with
                {
                    ImdbId = resolvedId,
                    SourceId = string.IsNullOrWhiteSpace(candidate.SourceId) ? resolvedId ?? string.Empty : candidate.SourceId,
                    Title = string.IsNullOrWhiteSpace(detail.Title) ? candidate.Title : detail.Title,
                    Year = ParseYear(detail.Year) ?? candidate.Year,
                    PosterUrl = detail.PosterUrl
                });
            }
            catch (OmdbException ex)
            {
                enriched.Add(candidate);
                if (ex.Kind is OmdbErrorKind.InvalidApiKey or OmdbErrorKind.RateLimited)
                {
                    // No point spending the remaining quota on poster lookups.
                    for (var j = i + 1; j < candidates.Count; j++)
                    {
                        enriched.Add(candidates[j]);
                    }

                    break;
                }
            }
        }

        return enriched;
    }

    private static bool LooksLikeInvalidImdbReference(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Contains("imdb.com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return trimmed.StartsWith("tt", StringComparison.OrdinalIgnoreCase) &&
               trimmed.Length > 2 &&
               trimmed[2..].All(char.IsAsciiDigit);
    }

    private static int? ParseYear(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            value.Trim().Length >= 4 &&
            int.TryParse(value.Trim().AsSpan(0, 4), out var year) &&
            year is >= 1870 and <= 2200)
        {
            return year;
        }

        return null;
    }

    private async Task<IReadOnlyList<OmdbSearchItem>> SearchWithFallbackAsync(string apiKey, string title, int? year, CancellationToken ct)
    {
        try
        {
            var results = await omdb.SearchAsync(apiKey, title, year, ct).ConfigureAwait(false);
            if (results.Count > 0)
            {
                return results;
            }
        }
        catch (OmdbException ex) when (ex.Kind == OmdbErrorKind.NotFound)
        {
            // Fall through to the year-less search.
        }

        if (year is null)
        {
            return [];
        }

        try
        {
            return await omdb.SearchAsync(apiKey, title, null, ct).ConfigureAwait(false);
        }
        catch (OmdbException ex) when (ex.Kind == OmdbErrorKind.NotFound)
        {
            return [];
        }
    }

    private static MovieMetadata Map(OmdbMovie omdb)
    {
        return new MovieMetadata
        {
            Title = omdb.Title.Trim(),
            OriginalTitle = omdb.OriginalTitle,
            Year = ParseYear(omdb.Year),
            Premiered = omdb.Released,
            RuntimeMinutes = omdb.RuntimeMinutes,
            Plot = omdb.Plot,
            RatedRaw = omdb.RatedRaw,
            ParentalRating = omdb.ParentalRating,
            Genres = omdb.Genres.ToList(),
            Director = omdb.Director,
            Writers = omdb.Writers,
            Actors = omdb.Actors,
            Language = omdb.Language,
            Country = omdb.Country,
            Awards = omdb.Awards,
            ImdbId = omdb.ImdbId,
            ImdbRating = omdb.ImdbRating,
            ImdbVotes = omdb.ImdbVotes,
            PosterUrl = omdb.PosterUrl,
            Credits = PersonNames.FromNameLists(omdb.Director, omdb.Writers, omdb.Actors)
        };
    }

    private static MovieMetadata MapTmdb(TmdbMovie tmdb)
    {
        var title = tmdb.Title.Trim();
        var originalTitle = !string.IsNullOrWhiteSpace(tmdb.OriginalTitle) &&
                            !tmdb.OriginalTitle.Trim().Equals(title, StringComparison.OrdinalIgnoreCase)
            ? tmdb.OriginalTitle.Trim()
            : null;
        return new MovieMetadata
        {
            Title = title,
            OriginalTitle = originalTitle,
            Year = tmdb.Released?.Year,
            Premiered = tmdb.Released,
            RuntimeMinutes = tmdb.RuntimeMinutes,
            Plot = tmdb.Plot,
            RatedRaw = tmdb.RatedRaw,
            ParentalRating = tmdb.ParentalRating,
            Genres = tmdb.Genres.ToList(),
            Director = tmdb.Director,
            Writers = tmdb.Writers,
            Actors = tmdb.Actors,
            Language = tmdb.Language,
            Country = tmdb.Country,
            ImdbId = tmdb.ImdbId,
            TmdbId = tmdb.TmdbId,
            PosterUrl = tmdb.PosterUrl,
            Tagline = CleanOptional(tmdb.Tagline),
            TrailerUrl = CleanOptional(tmdb.TrailerUrl),
            Credits = tmdb.Credits.Count > 0
                ? tmdb.Credits
                : PersonNames.FromNameLists(tmdb.Director, tmdb.Writers, tmdb.Actors)
        };
    }

    private static MovieMetadata MapFilmsLk(FilmsLkMovie film)
    {
        return new MovieMetadata
        {
            Title = film.Title.Trim(),
            OriginalTitle = film.SinhalaTitle,
            Year = film.Year,
            Premiered = film.Released,
            RuntimeMinutes = film.RuntimeMinutes,
            Plot = film.Plot,
            Genres = film.Genres.ToList(),
            Director = film.Director,
            Writers = film.Writers,
            Actors = film.Actors,
            Language = film.Language,
            Country = film.Country,
            PosterUrl = film.PosterUrl,
            Credits = PersonNames.FromNameLists(film.Director, film.Writers, film.Actors)
        };
    }

    private static MovieMetadata MapImdb(ImdbTitle title)
    {
        return new MovieMetadata
        {
            Title = title.Title.Trim(),
            OriginalTitle = title.OriginalTitle,
            Year = title.Year,
            RuntimeMinutes = title.RuntimeMinutes,
            Genres = title.Genres.ToList(),
            Director = title.Director,
            Writers = title.Writers,
            Actors = title.Actors,
            Language = title.Language,
            Country = title.Country,
            ImdbId = title.ImdbId,
            ImdbRating = title.Rating,
            ImdbVotes = title.Votes,
            PosterUrl = title.PosterUrl,
            Credits = PersonNames.FromNameLists(title.Director, title.Writers, title.Actors)
        };
    }

    private static void SyncStateWithDisk(Movie movie, MovieSidecarState state)
    {
        if (state.NfoKeptExternal && string.IsNullOrWhiteSpace(GetExistingNfoPathSafe(movie.FolderPath)))
        {
            state.NfoKeptExternal = false;
        }

        if (state.PosterKeptExternal && string.IsNullOrWhiteSpace(GetExistingPosterSafe(movie.FolderPath)))
        {
            state.PosterKeptExternal = false;
        }

        movie.NfoKeptExternal = state.NfoKeptExternal;
        movie.PosterKeptExternal = state.PosterKeptExternal;
    }

    private static string GetExistingNfoPathSafe(string folderPath)
    {
        var canonical = Path.Combine(folderPath, FileConventions.MovieNfoFileName);
        if (File.Exists(canonical))
        {
            return canonical;
        }

        try
        {
            return Directory.EnumerateFiles(folderPath, "*.nfo", SearchOption.TopDirectoryOnly).FirstOrDefault() ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string GetExistingPosterSafe(string folderPath)
    {
        foreach (var name in FileConventions.PosterFileNames)
        {
            if (File.Exists(Path.Combine(folderPath, name)))
            {
                return name;
            }
        }

        return string.Empty;
    }

    private static async Task<MetadataApplyResult> FailAsync(
        Persistence.MovieListingDbContext db,
        Movie movie,
        MovieSidecarState state,
        string message,
        bool abortRemaining,
        CancellationToken ct)
    {
        movie.State = MetadataState.Failed;
        movie.ErrorMessage = message;
        movie.NoticeMessage = null;
        movie.CandidatesJson = null;
        movie.NfoKeptExternal = state.NfoKeptExternal;
        movie.PosterKeptExternal = state.PosterKeptExternal;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return MetadataApplyResult.Failed(message, abortRemaining);
    }

    private static bool AbortRemaining(OmdbException ex) =>
        ex.Kind is OmdbErrorKind.InvalidApiKey or OmdbErrorKind.RateLimited;

    private static bool AbortRemaining(TmdbException ex) =>
        ex.Kind is TmdbErrorKind.InvalidCredential or TmdbErrorKind.RateLimited;

    private static string FriendlyMessage(OmdbException ex) => ex.Kind switch
    {
        OmdbErrorKind.InvalidApiKey => "OMDb rejected the API key. Update it in Settings.",
        OmdbErrorKind.RateLimited => "OMDb's request limit was reached. Try again later or upgrade your OMDb plan.",
        OmdbErrorKind.Network => "Could not reach OMDb. Check your connection and try again.",
        OmdbErrorKind.TooManyResults => ex.Message,
        _ => "OMDb returned a response that could not be read. Try again in a moment."
    };

    private static string FriendlyTmdbMessage(TmdbException ex) => ex.Kind switch
    {
        TmdbErrorKind.InvalidCredential => "TMDB rejected the API key. Update it in Settings.",
        TmdbErrorKind.RateLimited => "TMDB's request limit was reached. Try again later.",
        TmdbErrorKind.NotFound => "TMDB has no match for that title.",
        TmdbErrorKind.Network => string.IsNullOrWhiteSpace(ex.Message) ? "Could not reach TMDB. Check your connection and try again." : ex.Message,
        _ => "TMDB returned a response that could not be read. Try again in a moment."
    };

    private static string? CombineNotices(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first)) return second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        return first.TrimEnd() + " " + second;
    }
}
