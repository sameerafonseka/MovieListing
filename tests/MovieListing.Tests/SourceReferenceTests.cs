using MovieListing.Core.Utilities;

namespace MovieListing.Tests;

public class SourceReferenceTests
{
    [Theory]
    [InlineData("550", "550")]
    [InlineData(" 777 ", "777")]
    [InlineData("https://www.themoviedb.org/movie/550", "550")]
    [InlineData("http://www.themoviedb.org/movie/777-sinhala-night?language=en-US", "777")]
    [InlineData("https://themoviedb.org/movie/42/", "42")]
    [InlineData("www.themoviedb.org/movie/123", "123")]
    [InlineData("themoviedb.org/movie/456", "456")]
    [InlineData("//www.themoviedb.org/movie/789", "789")]
    public void TmdbReference_Parses_Movie_Ids_And_Links(string input, string expected)
    {
        Assert.True(TmdbReference.TryParseMovieId(input, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("The Matrix")]
    [InlineData("tt0133093")]
    [InlineData("https://www.themoviedb.org/tv/1399")]
    [InlineData("https://www.themoviedb.org/person/123")]
    [InlineData("https://www.themoviedb.org/movie/abc")]
    [InlineData("https://example.com/movie/550")]
    [InlineData("12345678901")]
    public void TmdbReference_Rejects_Non_Movie_References(string input)
    {
        Assert.False(TmdbReference.TryParseMovieId(input, out _));
    }

    [Theory]
    [InlineData("https://www.films.lk/visal-adare-Sinhala-film-2481.html", "/visal-adare-Sinhala-film-2481.html")]
    [InlineData("http://films.lk/kasi-Sinhala-film-9999.html", "/kasi-Sinhala-film-9999.html")]
    [InlineData("www.films.lk/kasi-Sinhala-film-9999.html", "/kasi-Sinhala-film-9999.html")]
    [InlineData("films.lk/kasi-Sinhala-film-9999.html?id=9999&lang=en", "/kasi-Sinhala-film-9999.html?id=9999&lang=en")]
    [InlineData("/kasi-Sinhala-film-9999.html", "/kasi-Sinhala-film-9999.html")]
    [InlineData("/kasi-Sinhala-film-9999.html?id=9999", "/kasi-Sinhala-film-9999.html?id=9999")]
    [InlineData("//www.films.lk/kasi-Sinhala-film-9999.html", "/kasi-Sinhala-film-9999.html")]
    public void FilmsLkReference_Parses_Film_Page_Links(string input, string expected)
    {
        Assert.True(FilmsLkReference.TryParsePagePath(input, out var path));
        Assert.Equal(expected, path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Kasi")]
    [InlineData("https://www.films.lk/films.php")]
    [InlineData("https://www.films.lk/")]
    [InlineData("https://example.com/kasi-Sinhala-film-9999.html")]
    [InlineData("/films.php")]
    [InlineData("kasi-Sinhala-film-9999.html")]
    public void FilmsLkReference_Rejects_Non_Film_Page_Links(string input)
    {
        Assert.False(FilmsLkReference.TryParsePagePath(input, out _));
    }
}
