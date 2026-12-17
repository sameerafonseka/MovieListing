using MovieListing.Core.Models;
using MovieListing.Core.Parsing;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class MovieNameParserTests
{
    [Theory]
    [InlineData("Ballerina (2025) [1080p] [BluRay] [5.1] [YTS.MX]", "Ballerina.2025.1080p.BluRay.x264.AAC5.1-[YTS.MX].mp4", "Ballerina", 2025)]
    [InlineData("Jungle Cruise (2021) [1080p] [BluRay] [5.1] [YTS.MX]", "Jungle.Cruise.2021.1080p.BluRay.x264.AAC5.1-[YTS.MX].mp4", "Jungle Cruise", 2021)]
    [InlineData("Black Sea (2014) [BluRay] [1080p] [YTS.AM]", "Black.Sea.2014.1080p.BluRay.x264-[YTS.AM].mp4", "Black Sea", 2014)]
    [InlineData("Carolina Caroline (2025) [1080p] [BluRay] [5.1] [YTS.GG - YTS.BZ]", "Carolina.Caroline.2025.1080p.BluRay.x264.AAC5.1-[YTS.GG].mp4", "Carolina Caroline", 2025)]
    [InlineData("Blade Runner 2049 (2017)", "Blade.Runner.2049.2017.1080p.mkv", "Blade Runner 2049", 2017)]
    [InlineData("2001 A Space Odyssey (1968)", "2001.A.Space.Odyssey.1968.mkv", "2001 A Space Odyssey", 1968)]
    [InlineData("Visal Adare  - විසල් ආදරේ (2024)", "Visal Adare  - විසල් ආදරේ (2024).mp4", "Visal Adare", 2024)]
    [InlineData("Yaaluwoda Yaaluida - යාළුවෝද යාළුයිද (2023)", "Yaaluwoda Yaaluida - යාළුවෝද යාළුයිද (2023).mp4", "Yaaluwoda Yaaluida", 2023)]
    [InlineData("විසල් ආදරේ (2024)", "විසල් ආදරේ (2024).mp4", "විසල් ආදරේ", 2024)]
    public void Parse_Uses_folder_name_and_year(string folder, string video, string expectedTitle, int expectedYear)
    {
        var parsed = MovieNameParser.Parse(folder, video);
        Assert.Equal(expectedTitle, parsed.Title);
        Assert.Equal(expectedYear, parsed.Year);
    }

    [Fact]
    public void Parse_Falls_back_to_video_file_when_folder_has_no_year()
    {
        var parsed = MovieNameParser.Parse("Downloads", "The.Matrix.1999.1080p.BluRay.x264-GROUP.mkv");
        Assert.Equal("The Matrix", parsed.Title);
        Assert.Equal(1999, parsed.Year);
    }

    [Fact]
    public void Parse_Strips_release_tokens_when_no_year_exists()
    {
        var parsed = MovieNameParser.Parse("Unsorted", "Some.Great.Film.1080p.BluRay.x264-GROUP.mkv");
        Assert.Equal("Some Great Film", parsed.Title);
        Assert.Null(parsed.Year);
    }

    [Theory]
    [InlineData("R", ParentalRating.R)]
    [InlineData("PG-13", ParentalRating.PG13)]
    [InlineData("pg 13", ParentalRating.PG13)]
    [InlineData("Rated R", ParentalRating.R)]
    [InlineData("TV-MA", ParentalRating.TVMA)]
    [InlineData("TV-Y7-FV", ParentalRating.TVY7)]
    [InlineData("Not Rated", ParentalRating.Unrated)]
    [InlineData("Unrated", ParentalRating.Unrated)]
    [InlineData("N/A", ParentalRating.Unknown)]
    [InlineData("", ParentalRating.Unknown)]
    [InlineData("Something else", ParentalRating.Unknown)]
    public void ParentalRatings_Normalize(string raw, ParentalRating expected)
    {
        Assert.Equal(expected, ParentalRatings.Normalize(raw));
    }

    [Fact]
    public void ParentalRatings_Have_Tooltip_Descriptions()
    {
        foreach (var rating in ParentalRatings.All)
        {
            var description = rating.ToDescription();
            Assert.False(string.IsNullOrWhiteSpace(description));
            Assert.Contains("—", description);
        }

        Assert.Contains("all ages", ParentalRating.G.ToDescription(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("age 7", ParentalRating.TVY7.ToDescription(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("adults", ParentalRating.TVMA.ToDescription(), StringComparison.OrdinalIgnoreCase);
    }
}

public class ImdbReferenceTests
{
    [Theory]
    [InlineData("tt0133093", "tt0133093")]
    [InlineData("  TT0133093  ", "tt0133093")]
    [InlineData("https://www.imdb.com/title/tt0133093/", "tt0133093")]
    [InlineData("https://www.imdb.com/title/tt0133093/?ref_=fn_all_ttl_1", "tt0133093")]
    [InlineData("https://m.imdb.com/title/tt0133093/", "tt0133093")]
    [InlineData("imdb.com/title/tt0133093", "tt0133093")]
    [InlineData("https://www.imdb.com/es/title/tt0133093/", "tt0133093")]
    [InlineData("http://www.imdb.com/title/tt12345678/reference/", "tt12345678")]
    public void TryParseImdbId_Accepts_Ids_And_Imdb_Title_Urls(string input, string expected)
    {
        Assert.True(ImdbReference.TryParseImdbId(input, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("The Matrix")]
    [InlineData("tt123")]
    [InlineData("https://www.imdb.com/name/nm0000206/")]
    [InlineData("https://www.imdb.com/title/nm0000206/")]
    [InlineData("nottt0133093")]
    [InlineData("https://example.com/title/tt0133093/")]
    public void TryParseImdbId_Rejects_Non_Title_References(string input)
    {
        Assert.False(ImdbReference.TryParseImdbId(input, out _));
    }

    [Fact]
    public void GetTitleUrl_Builds_Canonical_Imdb_Link()
    {
        Assert.Equal("https://www.imdb.com/title/tt0133093/", ImdbReference.GetTitleUrl("TT0133093"));
        Assert.Equal("https://www.imdb.com/", ImdbReference.GetTitleUrl("not-an-id"));
    }
}

public class MetadataMatcherTests
{
    private static OmdbSearchItem Item(string title, int? year, string id) => new(title, year, id, null);

    [Fact]
    public void Exact_title_and_year_is_auto_matched()
    {
        var decision = MetadataMatcher.Decide("Ballerina", 2025, [Item("Ballerina", 2025, "tt1")]);
        Assert.Equal(MatchDecisionKind.AutoMatch, decision.Kind);
        Assert.Equal("tt1", decision.Best?.ImdbId);
    }

    [Fact]
    public void Matching_year_wins_over_a_remake_with_the_same_title()
    {
        var decision = MetadataMatcher.Decide("The Thing", 2011, [Item("The Thing", 1982, "tt1"), Item("The Thing", 2011, "tt2")]);
        Assert.Equal(MatchDecisionKind.AutoMatch, decision.Kind);
        Assert.Equal("tt2", decision.Best?.ImdbId);
    }

    [Fact]
    public void Without_a_year_two_same_titles_need_review()
    {
        var decision = MetadataMatcher.Decide("The Thing", null, [Item("The Thing", 1982, "tt1"), Item("The Thing", 2011, "tt2")]);
        Assert.Equal(MatchDecisionKind.NeedsReview, decision.Kind);
        Assert.Null(decision.Best);
    }

    [Fact]
    public void Clearly_unrelated_title_needs_review_or_no_match()
    {
        var decision = MetadataMatcher.Decide("Ballerina", 2025, [Item("Totally Different Movie", 2025, "tt9")]);
        Assert.NotEqual(MatchDecisionKind.AutoMatch, decision.Kind);
    }

    [Fact]
    public void Empty_results_are_no_match()
    {
        var decision = MetadataMatcher.Decide("Nothing", 2000, []);
        Assert.Equal(MatchDecisionKind.NoMatch, decision.Kind);
    }

    [Fact]
    public void NormalizeTitle_handles_accents_articles_and_ampersands()
    {
        Assert.Equal("leon", MetadataMatcher.NormalizeTitle("Léon"));
        Assert.Equal("thing", MetadataMatcher.NormalizeTitle("The Thing"));
        Assert.Equal("law and order", MetadataMatcher.NormalizeTitle("Law & Order"));
    }
}
