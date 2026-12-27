namespace MovieListing.Core.Models;

/// <summary>The jobs MovieListing tracks for a person on a film. Stored by enum value in SQLite.</summary>
public enum CreditRole
{
    Director = 0,
    Writer = 1,
    Actor = 2,
    Producer = 3,
    Composer = 4,
    Cinematographer = 5,
    Editor = 6
}

/// <summary>A person shared by films, deduplicated by <see cref="NormalizedName"/>.</summary>
public sealed class Person
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public List<MovieCredit> Credits { get; set; } = [];
}

/// <summary>One person's credit on one film in one role.</summary>
public sealed class MovieCredit
{
    public Guid MovieId { get; set; }
    public Guid PersonId { get; set; }
    public CreditRole Role { get; set; }

    /// <summary>The character played (actors only, when the source supplies it).</summary>
    public string? Character { get; set; }

    /// <summary>Billing order for cast credits, lowest first.</summary>
    public int? Order { get; set; }

    /// <summary>The source's raw job title(s), for example "Screenplay, Story" for writers.</summary>
    public string? Job { get; set; }

    public Movie? Movie { get; set; }
    public Person? Person { get; set; }
}

/// <summary>A credit as extracted from a metadata source before it is linked to a Person row.</summary>
public sealed record PersonCredit(string Name, CreditRole Role, string? Character = null, int? Order = null, string? Job = null);

/// <summary>A person with their film count and roles inside the current library or playlist scope.</summary>
public sealed record PersonSummary
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int MovieCount { get; init; }
    public IReadOnlyList<CreditRole> Roles { get; init; } = [];

    /// <summary>Number of distinct films per role the person is credited in.</summary>
    public IReadOnlyDictionary<CreditRole, int> RoleCounts { get; init; } = new Dictionary<CreditRole, int>();
}
