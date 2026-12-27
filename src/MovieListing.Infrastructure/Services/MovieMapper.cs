using MovieListing.Core.Models;
using MovieListing.Core.Utilities;

namespace MovieListing.Infrastructure.Services;

/// <summary>Maps parsed metadata onto a tracked Movie entity without replacing its tracked genre rows.</summary>
internal static class MovieMapper
{
    public static void Apply(Movie movie, MovieMetadata metadata, string source)
    {
        if (!string.IsNullOrWhiteSpace(metadata.Title))
        {
            movie.Title = metadata.Title.Trim();
        }

        if (!string.IsNullOrWhiteSpace(metadata.OriginalTitle))
        {
            movie.OriginalTitle = metadata.OriginalTitle;
        }
        else if (!MovieTitleFormatter.ContainsSinhala(movie.OriginalTitle))
        {
            movie.OriginalTitle = MovieTitleFormatter.ExtractSinhalaTitle(movie.FolderName, movie.VideoFileName)
                ?? movie.OriginalTitle;
        }
        movie.Year = metadata.Year;
        movie.Premiered = metadata.Premiered;
        movie.RuntimeMinutes = metadata.RuntimeMinutes;
        movie.Plot = metadata.Plot;
        movie.Tagline = metadata.Tagline;
        movie.RatedRaw = metadata.RatedRaw;
        movie.ParentalRating = metadata.ParentalRating == ParentalRating.Unknown && !string.IsNullOrWhiteSpace(metadata.RatedRaw)
            ? ParentalRatings.Normalize(metadata.RatedRaw)
            : metadata.ParentalRating;
        movie.Director = metadata.Director;
        movie.Writers = metadata.Writers;
        movie.Actors = metadata.Actors;
        movie.Language = metadata.Language;
        movie.Country = metadata.Country;
        movie.Awards = metadata.Awards;
        movie.ImdbId = metadata.ImdbId;
        if (!string.IsNullOrWhiteSpace(metadata.TmdbId))
        {
            movie.TmdbId = metadata.TmdbId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(metadata.TrailerUrl))
        {
            movie.TrailerUrl = metadata.TrailerUrl.Trim();
        }

        movie.ImdbRating = metadata.ImdbRating;
        movie.ImdbVotes = metadata.ImdbVotes;
        movie.Source = source;

        ReplaceGenres(movie, metadata.Genres);
    }

    public static void ReplaceGenres(Movie movie, IEnumerable<string> genres)
    {
        var desired = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in genres)
        {
            var name = raw.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            if (name.Length > 64)
            {
                name = name[..64];
            }

            if (seen.Add(name))
            {
                desired.Add(name);
            }
        }

        // Update the tracked collection in place so EF never inserts a row with the same key it is deleting.
        var existing = movie.MovieGenres.ToList();
        foreach (var genre in existing)
        {
            if (!desired.Contains(genre.Name, StringComparer.OrdinalIgnoreCase))
            {
                movie.MovieGenres.Remove(genre);
            }
        }

        var existingNames = new HashSet<string>(movie.MovieGenres.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var name in desired)
        {
            if (existingNames.Add(name))
            {
                movie.MovieGenres.Add(new MovieGenre { MovieId = movie.Id, Name = name });
            }
        }
    }
}
