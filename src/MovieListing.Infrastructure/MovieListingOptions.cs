namespace MovieListing.Infrastructure;

/// <summary>Host-supplied paths and endpoints. Keeping these in options lets tests and a future MAUI host redirect storage.</summary>
public sealed class MovieListingOptions
{
    public string AppDataDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieListing");

    public string? DefaultLibraryPath { get; set; }

    public string OmdbBaseUrl { get; set; } = "https://www.omdbapi.com/";

    /// <summary>
    /// Optional "canonical=local" folder mappings, for example "D:\Films=/films". The canonical side is what
    /// catalog.db stores; the local side is where the folder is mounted on this host. Leave empty when the
    /// host uses the same paths as the catalog.
    /// </summary>
    public string[] PathMappings { get; set; } = [];
}
