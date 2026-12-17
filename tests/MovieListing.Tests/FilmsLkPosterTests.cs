using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class FilmsLkSearchParserTests
{
    private const string SampleSearchHtml = """
        <div class="search-film-grid">
          <a class="film-card" href="/visal-adare-Sinhala-film-2481.html">
            <div class="film-card__frame">
              <img src="/uploads/films/profiles/small/Visal-Adare-sri-lanka-Sinhala-film-2481.jpg" alt="Visal Adare" loading="lazy">
              <span class="film-card__badge film-card__badge--released">Released</span>
            </div>
            <div class="film-card__title">Visal Adare</div>
            <div class="film-card__sinhala">විසල් ආදරේ</div>
            <div class="film-card__meta">
              <span class="film-card__film-no">1402</span>
              <span>03 May 2024</span>
            </div>
          </a>
          <a class="film-card" href="/yaluwoda-yaluida-Sinhala-film-2455.html">
            <div class="film-card__frame">
              <img src="/uploads/films/profiles/small/Yaluwoda-Yaluida-sri-lanka--film-2455.jpg" alt="Yaluwoda Yaluida" loading="lazy">
            </div>
            <div class="film-card__title">Yaluwoda Yaluida</div>
            <div class="film-card__sinhala">යාළුවෝද යාළුයිද?</div>
          </a>
          <a class="film-card" href="/other-film.html">
            <div class="film-card__frame">
              <img src="/uploads/films/profiles/small/Other-1.jpg" alt="Other" loading="lazy">
            </div>
            <div class="film-card__title">Another Film</div>
            <div class="film-card__sinhala">වෙනත් චිත්‍රපටයක්</div>
            <div class="film-card__meta"><span>01 Jan 2020</span></div>
          </a>
        </div>
        """;

    [Fact]
    public void Parse_Extracts_Film_Cards_And_Absolute_Poster_Urls()
    {
        var results = FilmsLkSearchParser.Parse(SampleSearchHtml);

        Assert.Equal(3, results.Count);
        var visal = results[0];
        Assert.Equal("Visal Adare", visal.Title);
        Assert.Equal("විසල් ආදරේ", visal.SinhalaTitle);
        Assert.Equal(2024, visal.Year);
        Assert.Equal("https://www.films.lk/uploads/films/profiles/small/Visal-Adare-sri-lanka-Sinhala-film-2481.jpg", visal.PosterUrl);
        Assert.Equal("/visal-adare-Sinhala-film-2481.html", visal.PagePath);

        var yalu = results[1];
        Assert.Equal("Yaluwoda Yaluida", yalu.Title);
        Assert.Equal("යාළුවෝද යාළුයිද?", yalu.SinhalaTitle);
        Assert.Null(yalu.Year);
        Assert.NotNull(yalu.PosterUrl);
    }

    [Fact]
    public void PickBest_Matches_English_Title_And_Year()
    {
        var results = FilmsLkSearchParser.Parse(SampleSearchHtml);
        var match = FilmsLkSearchParser.PickBest(results, "Visal Adare", "විසල් ආදරේ", 2024);

        Assert.NotNull(match);
        Assert.Equal("Visal Adare", match!.Title);
    }

    [Fact]
    public void PickBest_Matches_Sinhala_Title_When_English_Spelling_Differs()
    {
        var results = FilmsLkSearchParser.Parse(SampleSearchHtml);
        var match = FilmsLkSearchParser.PickBest(results, "Yaaluwoda Yaaluida", "යාළුවෝද යාළුයිද", 2023);

        Assert.NotNull(match);
        Assert.Equal("Yaluwoda Yaluida", match!.Title);
    }

    [Fact]
    public void PickBest_Rejects_Unrelated_Results()
    {
        var results = FilmsLkSearchParser.Parse(SampleSearchHtml);

        Assert.Null(FilmsLkSearchParser.PickBest(results, "Some Other Movie", null, 2024));
        Assert.Null(FilmsLkSearchParser.PickBest(results, "Visal Adare", "විසල් ආදරේ", 1990));
    }
}
