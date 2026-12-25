using MovieListing.Core.Models;

namespace MovieListing.Core.Utilities;

/// <summary>Display names, source mapping and external links for the supported metadata providers.</summary>
public static class MetadataSources
{
    public const string OmdbName = "OMDb";
    public const string TmdbName = "TMDB";
    public const string FilmsLkName = "films.lk";
    public const string ImdbName = "IMDb";
    public const string ExistingNfoName = "Existing NFO";

    public static MetadataSource FromStoredName(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return MetadataSource.Omdb;
        }

        var value = source.Trim();
        if (value.Equals(TmdbName, StringComparison.OrdinalIgnoreCase))
        {
            return MetadataSource.Tmdb;
        }

        if (value.Equals(FilmsLkName, StringComparison.OrdinalIgnoreCase))
        {
            return MetadataSource.FilmsLk;
        }

        if (value.Equals(ImdbName, StringComparison.OrdinalIgnoreCase))
        {
            return MetadataSource.Imdb;
        }

        // Older manual OMDb matches were stored as "OMDb (manual match)".
        return MetadataSource.Omdb;
    }

    public static string Name(MetadataSource source) => source switch
    {
        MetadataSource.Tmdb => TmdbName,
        MetadataSource.FilmsLk => FilmsLkName,
        MetadataSource.Imdb => ImdbName,
        _ => OmdbName
    };

    public static string GetSourceUrl(MetadataSource source, string? sourceId, string? imdbId = null)
    {
        switch (source)
        {
            case MetadataSource.Tmdb when !string.IsNullOrWhiteSpace(sourceId) && sourceId.All(char.IsAsciiDigit):
                return $"https://www.themoviedb.org/movie/{sourceId.Trim()}";
            case MetadataSource.FilmsLk when !string.IsNullOrWhiteSpace(sourceId):
                return "https://www.films.lk/" + sourceId.Trim().TrimStart('/');
            case MetadataSource.Imdb when !string.IsNullOrWhiteSpace(sourceId):
                return ImdbReference.GetTitleUrl(sourceId);
            default:
                return ImdbReference.GetTitleUrl(imdbId ?? string.Empty);
        }
    }

    public static string GetCandidateReference(MovieCandidate candidate) => candidate.Source switch
    {
        MetadataSource.Omdb => candidate.ImdbId ?? candidate.Key,
        MetadataSource.Tmdb => $"TMDB #{candidate.Key}",
        MetadataSource.FilmsLk => "Film page",
        MetadataSource.Imdb => candidate.Key,
        _ => candidate.Key
    };

    public static string GetCandidateUrl(MovieCandidate candidate) => candidate.Source switch
    {
        MetadataSource.Omdb => ImdbReference.GetTitleUrl(candidate.ImdbId ?? string.Empty),
        MetadataSource.Tmdb => GetSourceUrl(MetadataSource.Tmdb, candidate.Key),
        MetadataSource.FilmsLk => GetSourceUrl(MetadataSource.FilmsLk, candidate.Key),
        MetadataSource.Imdb => ImdbReference.GetTitleUrl(candidate.ImdbId ?? candidate.Key),
        _ => ImdbReference.GetTitleUrl(candidate.ImdbId ?? string.Empty)
    };

    public static bool IsCurrentMatch(Movie movie, MovieCandidate candidate)
    {
        var movieSource = FromStoredName(movie.Source);
        if (movieSource != candidate.Source)
        {
            return false;
        }

        return candidate.Source == MetadataSource.Omdb
            ? !string.IsNullOrWhiteSpace(candidate.ImdbId) &&
              string.Equals(candidate.ImdbId, movie.ImdbId, StringComparison.OrdinalIgnoreCase)
            : !string.IsNullOrWhiteSpace(movie.SourceId) &&
              string.Equals(candidate.Key, movie.SourceId.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
