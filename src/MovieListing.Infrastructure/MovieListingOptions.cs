namespace MovieListing.Infrastructure;

/// <summary>Host-supplied paths and endpoints. Keeping these in options lets tests and a future MAUI host redirect storage.</summary>
public sealed class MovieListingOptions
{
    public string AppDataDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieListing");

    public string? DefaultLibraryPath { get; set; }

    public string OmdbBaseUrl { get; set; } = "https://www.omdbapi.com/";
}
