using MovieListing.Core.Models;
using MovieListing.Core.Utilities;

namespace MovieListing.Tests;

public class MovieTitleFormatterTests
{
    private static Movie SinhalaMovie() => new()
    {
        Title = "Visal Adare",
        OriginalTitle = "විසල් ආදරේ",
        Language = "Sinhala",
        FolderName = "Visal Adare  - විසල් ආදරේ (2024)",
        VideoFileName = "Visal Adare  - විසල් ආදරේ (2024).mp4"
    };

    [Fact]
    public void Sinhala_movie_displays_english_then_sinhala_title()
    {
        var movie = SinhalaMovie();

        Assert.True(MovieTitleFormatter.IsSinhala(movie));
        Assert.Equal("Visal Adare - විසල් ආදරේ", MovieTitleFormatter.Format(movie));
        Assert.False(MovieTitleFormatter.ShowsOriginalTitleSeparately(movie));
    }

    [Fact]
    public void Sinhala_title_is_extracted_from_folder_when_original_title_is_missing()
    {
        var movie = SinhalaMovie();
        movie.OriginalTitle = null;

        Assert.Equal("විසල් ආදරේ", MovieTitleFormatter.GetSinhalaTitle(movie));
        Assert.Equal("Visal Adare - විසල් ආදරේ", MovieTitleFormatter.Format(movie));
    }

    [Fact]
    public void Unfetched_sinhala_folder_is_recognised_by_its_script()
    {
        var movie = new Movie
        {
            Title = "Yaaluwoda Yaaluida",
            Language = null,
            FolderName = "Yaaluwoda Yaaluida - යාළුවෝද යාළුයිද (2023)",
            VideoFileName = "Yaaluwoda Yaaluida - යාළුවෝද යාළුයිද (2023).mp4"
        };

        Assert.True(MovieTitleFormatter.IsSinhala(movie));
        Assert.Equal("Yaaluwoda Yaaluida - යාළුවෝද යාළුයිද", MovieTitleFormatter.Format(movie));
    }

    [Fact]
    public void Sinhala_language_without_a_sinhala_title_keeps_the_plain_title()
    {
        var movie = new Movie
        {
            Title = "Some Film",
            Language = "Sinhala, English",
            FolderName = "Some Film (2024)",
            VideoFileName = "Some.Film.2024.mp4"
        };

        Assert.True(MovieTitleFormatter.IsSinhala(movie));
        Assert.Equal("Some Film", MovieTitleFormatter.Format(movie));
    }

    [Fact]
    public void Title_that_is_already_sinhala_is_not_duplicated()
    {
        var movie = new Movie
        {
            Title = "විසල් ආදරේ",
            Language = "Sinhala",
            FolderName = "විසල් ආදරේ (2024)",
            VideoFileName = "විසල් ආදරේ (2024).mp4"
        };

        Assert.Equal("විසල් ආදරේ", MovieTitleFormatter.Format(movie));
    }

    [Fact]
    public void English_movie_keeps_its_plain_title_and_separate_original_title()
    {
        var movie = new Movie
        {
            Title = "The Intouchables",
            OriginalTitle = "Intouchables",
            Language = "French",
            FolderName = "The Intouchables (2011)",
            VideoFileName = "The.Intouchables.2011.mp4"
        };

        Assert.False(MovieTitleFormatter.IsSinhala(movie));
        Assert.Equal("The Intouchables", MovieTitleFormatter.Format(movie));
        Assert.True(MovieTitleFormatter.ShowsOriginalTitleSeparately(movie));
    }

    [Fact]
    public void English_language_metadata_wins_over_sinhala_script_in_folder()
    {
        var movie = new Movie
        {
            Title = "Some Film",
            Language = "English",
            FolderName = "Some Film - විසල් (2024)",
            VideoFileName = "Some.Film.2024.mp4"
        };

        Assert.False(MovieTitleFormatter.IsSinhala(movie));
        Assert.Equal("Some Film", MovieTitleFormatter.Format(movie));
    }
}
