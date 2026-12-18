using MovieListing.Core.Models;
using MovieListing.Core.Utilities;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class ImdbParentsGuideParserTests
{
    [Fact]
    public void Parse_Reads_Sex_Nudity_And_Violence_Severities()
    {
        const string json = """
            {
              "data": {
                "title": {
                  "parentsGuide": {
                    "categories": [
                      { "category": { "text": "Sex & Nudity" }, "severity": { "text": "None" } },
                      { "category": { "text": "Violence & Gore" }, "severity": { "text": "Severe" } },
                      { "category": { "text": "Profanity" }, "severity": { "text": "Moderate" } }
                    ]
                  }
                }
              }
            }
            """;

        var ratings = ImdbParentsGuideParser.Parse(json);

        Assert.NotNull(ratings);
        Assert.Equal(ContentSeverity.None, ratings!.SexNudity);
        Assert.Equal(ContentSeverity.Severe, ratings.Violence);
    }

    [Fact]
    public void Parse_Returns_Unknown_When_Title_Has_No_Parents_Guide()
    {
        const string json = """
            { "data": { "title": { "parentsGuide": { "categories": null } } } }
            """;

        var ratings = ImdbParentsGuideParser.Parse(json);

        Assert.NotNull(ratings);
        Assert.Equal(ContentSeverity.Unknown, ratings!.SexNudity);
        Assert.Equal(ContentSeverity.Unknown, ratings.Violence);
    }

    [Fact]
    public void Parse_Returns_Null_For_Error_Responses_And_Bad_Json()
    {
        Assert.Null(ImdbParentsGuideParser.Parse("""{ "errors": [{ "message": "boom" }] }"""));
        Assert.Null(ImdbParentsGuideParser.Parse(""));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ImdbParentsGuideParser.Parse("not json"));
    }

    [Fact]
    public void Severities_Have_Display_Names_And_Tooltips()
    {
        Assert.Equal("None", ContentSeverity.None.ToDisplayName());
        Assert.Equal("Severe", ContentSeverity.Severe.ToDisplayName());
        Assert.Equal("Unknown", ContentSeverity.Unknown.ToDisplayName());
        Assert.Contains("no content", ContentSeverity.None.ToDescription(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("graphic", ContentSeverity.Severe.ToDescription(), StringComparison.OrdinalIgnoreCase);
    }
}
