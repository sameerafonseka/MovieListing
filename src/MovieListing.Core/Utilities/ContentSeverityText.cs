using MovieListing.Core.Models;

namespace MovieListing.Core.Utilities;

public static class ContentSeverityText
{
    public static string ToDisplayName(this ContentSeverity severity) => severity switch
    {
        ContentSeverity.None => "None",
        ContentSeverity.Mild => "Mild",
        ContentSeverity.Moderate => "Moderate",
        ContentSeverity.Severe => "Severe",
        _ => "Unknown"
    };

    public static string ToDescription(this ContentSeverity severity) => severity switch
    {
        ContentSeverity.None => "None — no content of this kind reported.",
        ContentSeverity.Mild => "Mild — a small amount of content of this kind.",
        ContentSeverity.Moderate => "Moderate — a noticeable amount of content of this kind.",
        ContentSeverity.Severe => "Severe — frequent, strong, or graphic content of this kind.",
        _ => "Unknown — IMDb has no Parents Guide rating for this title."
    };
}
