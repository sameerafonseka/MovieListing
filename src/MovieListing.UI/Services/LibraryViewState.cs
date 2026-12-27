using MovieListing.Core.Models;

namespace MovieListing.UI.Services;

public sealed record SelectedPerson(Guid Id, string Name);

/// <summary>
/// Filter and sort state shared by the library page. Registered per host scope (circuit in Blazor Server,
/// singleton in a future MAUI Blazor Hybrid host) so returning from a film keeps the current view.
/// </summary>
public sealed class LibraryViewState
{
    public const int DefaultPageSize = 60;
    public const int MinPosterSize = 140;
    public const int MaxPosterSize = 320;
    public const int DefaultPosterSize = 210;

    public Guid? LibraryId { get; set; }
    public Guid? PlaylistId { get; set; }
    public int PosterSize { get; set; } = DefaultPosterSize;
    public string Search { get; set; } = string.Empty;
    public double? MinImdbRating { get; set; }
    public HashSet<ParentalRating> ParentalRatings { get; } = [];
    public HashSet<ContentSeverity> SexNuditySeverities { get; } = [];
    public HashSet<ContentSeverity> ViolenceSeverities { get; } = [];
    public HashSet<string> Languages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Genres { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>People selected in the People filter; a film must be credited to all of them.</summary>
    public List<SelectedPerson> People { get; } = [];
    public int? YearFrom { get; set; }
    public int? YearTo { get; set; }
    public int? MaxRuntimeMinutes { get; set; }
    public bool NeedsAttentionOnly { get; set; }
    public MovieSort Sort { get; set; } = MovieSort.Title;

    public int PageSize { get; set; } = DefaultPageSize;

    /// <summary>The window scroll offset saved when the user leaves the library page.</summary>
    public double ScrollY { get; set; }

    private bool _scopeInitialized;

    public int DrawerFilterCount =>
        (MinImdbRating.HasValue ? 1 : 0) +
        ParentalRatings.Count +
        SexNuditySeverities.Count +
        ViolenceSeverities.Count +
        Languages.Count +
        Genres.Count +
        People.Count +
        (YearFrom.HasValue || YearTo.HasValue ? 1 : 0) +
        (MaxRuntimeMinutes.HasValue ? 1 : 0);

    public bool HasPerson(Guid id) => People.Any(p => p.Id == id);

    public void AddPerson(Guid id, string name)
    {
        if (!HasPerson(id))
        {
            People.Add(new SelectedPerson(id, name));
        }
    }

    public void RemovePerson(Guid id) => People.RemoveAll(p => p.Id == id);

    /// <summary>Makes <paramref name="id"/> the only selected person, replacing any previous selection.</summary>
    public void SetOnlyPerson(Guid id, string name)
    {
        People.Clear();
        People.Add(new SelectedPerson(id, name));
    }

    public bool HasAnyFilter =>
        DrawerFilterCount > 0 || NeedsAttentionOnly || !string.IsNullOrWhiteSpace(Search);

    public MovieQuery BuildQuery()
    {
        return new MovieQuery
        {
            LibraryId = LibraryId,
            PlaylistId = PlaylistId,
            Search = string.IsNullOrWhiteSpace(Search) ? null : Search.Trim(),
            MinImdbRating = MinImdbRating,
            ParentalRatings = ParentalRatings.ToList(),
            SexNuditySeverities = SexNuditySeverities.ToList(),
            ViolenceSeverities = ViolenceSeverities.ToList(),
            Languages = Languages.ToList(),
            Genres = Genres.ToList(),
            PersonIds = People.Select(p => p.Id).ToList(),
            YearFrom = YearFrom,
            YearTo = YearTo,
            MaxRuntimeMinutes = MaxRuntimeMinutes,
            NeedsAttentionOnly = NeedsAttentionOnly,
            Sort = Sort,
            Take = PageSize
        };
    }

    /// <summary>
    /// Selects the current library scope and clears filters only when the scope actually changes.
    /// Returns false when returning to the same library (for example from a film detail page),
    /// so its filters, loaded pages and scroll offset can be restored.
    /// </summary>
    public bool EnsureScope(Guid? libraryId, Guid? playlistId = null)
    {
        if (_scopeInitialized && LibraryId == libraryId && PlaylistId == playlistId)
        {
            return false;
        }

        _scopeInitialized = true;
        LibraryId = libraryId;
        PlaylistId = playlistId;
        ClearFilters();
        ScrollY = 0;
        return true;
    }

    public void ClearFilters()
    {
        Search = string.Empty;
        MinImdbRating = null;
        ParentalRatings.Clear();
        SexNuditySeverities.Clear();
        ViolenceSeverities.Clear();
        Languages.Clear();
        Genres.Clear();
        People.Clear();
        YearFrom = null;
        YearTo = null;
        MaxRuntimeMinutes = null;
        NeedsAttentionOnly = false;
        PageSize = DefaultPageSize;
    }
}
