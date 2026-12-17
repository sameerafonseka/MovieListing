using System.Xml.Linq;
using MovieListing.Core.Models;
using MovieListing.Infrastructure.Storage;

namespace MovieListing.Tests;

public class NfoDocumentTests
{
    private static MovieMetadata SampleMetadata() => new()
    {
        Title = "Ballerina & Co. <2025>",
        OriginalTitle = "විසල් ආදරේ",
        Plot = "A plot with \"quotes\" & <tags>.",
        Year = 2025,
        Premiered = new DateOnly(2025, 6, 6),
        RuntimeMinutes = 124,
        RatedRaw = "R",
        ParentalRating = ParentalRating.R,
        Genres = ["Action", "Thriller", "Action"],
        Director = "Len Wiseman",
        Writers = "Shay Hatten, Second Writer",
        Actors = "Ana de Armas, Keanu Reeves",
        Country = "United States, Spain",
        Language = "English, Sinhala",
        ImdbId = "tt1000001",
        ImdbRating = 6.9,
        ImdbVotes = 42000
    };

    [Fact]
    public void Write_Produces_Standard_Kodi_Nfo_Tags()
    {
        var bytes = NfoDocument.Write(SampleMetadata());
        var doc = XDocument.Load(new MemoryStream(bytes));
        var root = doc.Root!;

        Assert.Equal("movie", root.Name.LocalName);
        Assert.Equal("Ballerina & Co. <2025>", (string?)root.Element("title"));
        Assert.Equal("විසල් ආදරේ", (string?)root.Element("originaltitle"));
        Assert.Equal("A plot with \"quotes\" & <tags>.", (string?)root.Element("plot"));
        Assert.Equal("2025-06-06", (string?)root.Element("premiered"));
        Assert.Equal("124", (string?)root.Element("runtime"));
        Assert.Equal("R", (string?)root.Element("mpaa"));

        var rating = root.Element("ratings")!.Element("rating")!;
        Assert.Equal("imdb", (string?)rating.Attribute("name"));
        Assert.Equal("10", (string?)rating.Attribute("max"));
        Assert.Equal("true", (string?)rating.Attribute("default"));
        Assert.Equal("6.9", (string?)rating.Element("value"));
        Assert.Equal("42000", (string?)rating.Element("votes"));

        Assert.Equal(["Action", "Thriller"], root.Elements("genre").Select(e => e.Value).ToArray());
        Assert.Equal(["Len Wiseman"], root.Elements("director").Select(e => e.Value).ToArray());
        Assert.Equal(["Shay Hatten", "Second Writer"], root.Elements("credits").Select(e => e.Value).ToArray());
        Assert.Equal(["Ana de Armas", "Keanu Reeves"], root.Elements("actor").Select(e => e.Element("name")!.Value).ToArray());
        Assert.Equal(["United States", "Spain"], root.Elements("country").Select(e => e.Value).ToArray());
        Assert.Equal(["English", "Sinhala"], root.Elements("language").Select(e => e.Value).ToArray());
        Assert.Equal("tt1000001", (string?)root.Element("uniqueid"));
        Assert.Equal("imdb", (string?)root.Element("uniqueid")!.Attribute("type"));

        // Local artwork is found by filename. URLs and machine paths must never leak into the NFO.
        var xml = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("posters.test", xml);
        Assert.DoesNotContain("<thumb", xml);
        Assert.DoesNotContain("<fanart", xml);
        Assert.DoesNotContain("D:\\", xml);
    }

    [Fact]
    public void WriteThenParse_RoundTrips_The_Common_Fields()
    {
        var bytes = NfoDocument.Write(SampleMetadata());
        var doc = XDocument.Load(new MemoryStream(bytes));
        var parsed = NfoDocument.Parse(doc);

        Assert.NotNull(parsed);
        Assert.Equal("Ballerina & Co. <2025>", parsed!.Title);
        Assert.Equal("විසල් ආදරේ", parsed.OriginalTitle);
        Assert.Equal(2025, parsed.Year);
        Assert.Equal(new DateOnly(2025, 6, 6), parsed.Premiered);
        Assert.Equal(124, parsed.RuntimeMinutes);
        Assert.Equal(ParentalRating.R, parsed.ParentalRating);
        Assert.Equal(6.9, parsed.ImdbRating);
        Assert.Equal(42000, parsed.ImdbVotes);
        Assert.Equal("tt1000001", parsed.ImdbId);
        Assert.Equal(["Action", "Thriller"], parsed.Genres);
        Assert.Equal("Len Wiseman", parsed.Director);
        Assert.Equal("Shay Hatten, Second Writer", parsed.Writers);
        Assert.Equal("Ana de Armas, Keanu Reeves", parsed.Actors);
        Assert.Equal("United States, Spain", parsed.Country);
        Assert.Equal("English, Sinhala", parsed.Language);
    }

    [Fact]
    public void Parse_Reads_Legacy_Jellyfin_Nfo()
    {
        var doc = XDocument.Parse(SampleNfo.ExistingFilm);
        var parsed = NfoDocument.Parse(doc);

        Assert.NotNull(parsed);
        Assert.Equal("Existing Film", parsed!.Title);
        Assert.Equal(2024, parsed.Year);
        Assert.Equal(112, parsed.RuntimeMinutes);
        Assert.Equal(ParentalRating.PG13, parsed.ParentalRating);
        Assert.Equal(7.4, parsed.ImdbRating!.Value, 3);
        Assert.Equal("tt2000002", parsed.ImdbId);
        Assert.Equal("Old Director", parsed.Director);
        Assert.Equal(["Drama", "Mystery"], parsed.Genres);
        Assert.Equal("An existing plot from another tool.", parsed.Plot);
    }

    [Fact]
    public void Parse_Rejects_NonMovie_Roots_And_Dtd()
    {
        Assert.Null(NfoDocument.Parse(XDocument.Parse("<tvshow><title>Not a film</title></tvshow>")));

        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "evil.nfo");
        File.WriteAllText(path, """
            <?xml version="1.0"?>
            <!DOCTYPE movie [<!ENTITY x "boom">]>
            <movie><title>&x;</title></movie>
            """);
        Assert.Null(NfoDocument.ParseFile(path));
    }
}

public class MovieFileStoreTests
{
    private static MovieMetadata Metadata() => new()
    {
        Title = "Test Film",
        Year = 2025,
        ParentalRating = ParentalRating.PG13,
        RatedRaw = "PG-13",
        Genres = ["Drama"],
        ImdbId = "tt1234567",
        ImdbRating = 7.1,
        ImdbVotes = 100,
        RuntimeMinutes = 100
    };

    [Fact]
    public async Task Writing_Nfo_And_Poster_Records_Ownership_Hashes()
    {
        using var temp = new TempDirectory();
        var store = new MovieFileStore();
        var state = store.ReadState(temp.Path);

        await store.WriteNfoAsync(temp.Path, Metadata(), state);
        await store.WritePosterAsync(temp.Path, StubPosterHandler.JpegBytes, ".jpg", state);
        state.ImdbId = "tt1234567";
        state.Source = "OMDb";
        store.SaveState(temp.Path, state);

        Assert.True(File.Exists(Path.Combine(temp.Path, "movie.nfo")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "poster.jpg")));
        Assert.True(File.Exists(Path.Combine(temp.Path, ".movievault", "movie.json")));
        Assert.True(store.IsOwnedAndUnchanged(temp.Path, "movie.nfo", state));
        Assert.True(store.IsOwnedAndUnchanged(temp.Path, "poster.jpg", state));
        Assert.False(store.HasUnownedFileConflict(temp.Path, state, false, out _));

        var reloaded = store.ReadState(temp.Path);
        Assert.Equal("OMDb", reloaded.Source);
        Assert.Equal("tt1234567", reloaded.ImdbId);
        Assert.True(store.IsOwnedAndUnchanged(temp.Path, "movie.nfo", reloaded));

        // No temp files left behind by the atomic writes.
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task External_Edit_Removes_Permission_To_Overwrite()
    {
        using var temp = new TempDirectory();
        var store = new MovieFileStore();
        var state = store.ReadState(temp.Path);
        await store.WriteNfoAsync(temp.Path, Metadata(), state);
        store.SaveState(temp.Path, state);

        File.AppendAllText(Path.Combine(temp.Path, "movie.nfo"), "\n<!-- user edit -->");

        Assert.False(store.IsOwnedAndUnchanged(temp.Path, "movie.nfo", state));
        Assert.True(store.HasUnownedFileConflict(temp.Path, state, false, out var description));
        Assert.Contains("movie.nfo", description);
    }

    [Fact]
    public async Task Backup_Moves_Preexisting_Files_Without_Losing_Them()
    {
        using var temp = new TempDirectory();
        var store = new MovieFileStore();
        var originalNfo = "my own nfo";
        var originalPoster = new byte[] { 1, 2, 3, 4, 5 };
        File.WriteAllText(Path.Combine(temp.Path, "movie.nfo"), originalNfo);
        File.WriteAllBytes(Path.Combine(temp.Path, "poster.jpg"), originalPoster);

        var state = store.ReadState(temp.Path);
        Assert.True(store.HasUnownedFileConflict(temp.Path, state, false, out var description));
        Assert.Contains("movie.nfo", description);
        Assert.Contains("poster.jpg", description);

        var backup = store.BackupConflictingFiles(temp.Path, state);
        store.SaveState(temp.Path, state);

        Assert.False(File.Exists(Path.Combine(temp.Path, "movie.nfo")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "poster.jpg")));
        Assert.Equal(originalNfo, File.ReadAllText(Path.Combine(backup, "movie.nfo")));
        Assert.Equal(originalPoster, File.ReadAllBytes(Path.Combine(backup, "poster.jpg")));
        Assert.StartsWith(Path.Combine(temp.Path, ".movievault", "backups"), backup, StringComparison.OrdinalIgnoreCase);
        Assert.False(store.HasUnownedFileConflict(temp.Path, state, false, out _));

        // The old files are now safe to replace with owned ones.
        await store.WriteNfoAsync(temp.Path, Metadata(), state);
        await store.WritePosterAsync(temp.Path, StubPosterHandler.JpegBytes, ".jpg", state);
        store.SaveState(temp.Path, state);
        Assert.True(store.IsOwnedAndUnchanged(temp.Path, "movie.nfo", state));
        Assert.Equal(originalNfo, File.ReadAllText(Path.Combine(backup, "movie.nfo")));
    }

    [Fact]
    public void Backups_Do_Not_Collide_When_Run_Twice_In_One_Second()
    {
        using var temp = new TempDirectory();
        var store = new MovieFileStore();
        var state = store.ReadState(temp.Path);
        File.WriteAllText(Path.Combine(temp.Path, "movie.nfo"), "first");
        var backup1 = store.BackupConflictingFiles(temp.Path, state);
        File.WriteAllText(Path.Combine(temp.Path, "movie.nfo"), "second");
        var backup2 = store.BackupConflictingFiles(temp.Path, state);

        Assert.NotEqual(backup1, backup2);
        Assert.Equal("first", File.ReadAllText(Path.Combine(backup1, "movie.nfo")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(backup2, "movie.nfo")));
    }
}
