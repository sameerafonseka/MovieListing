using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MovieListing.Core.Models;
using MovieListing.Core.Utilities;

namespace MovieListing.Infrastructure.Storage;

/// <summary>
/// Reads and writes the Kodi movie NFO format shared by Jellyfin and Plex's NFO Movie agent.
/// Only portable movie facts are stored here. Local artwork is referenced by its well-known
/// file name (poster.jpg) rather than by a path inside the XML.
/// </summary>
public static class NfoDocument
{
    private static readonly XName Movie = "movie";

    public static byte[] Write(MovieMetadata metadata)
    {
        var root = new XElement(Movie);

        AddIfNotEmpty(root, "title", metadata.Title);
        AddIfNotEmpty(root, "originaltitle", metadata.OriginalTitle);
        AddIfNotEmpty(root, "plot", metadata.Plot);
        AddIfNotEmpty(root, "tagline", metadata.Tagline);
        AddIfNotEmpty(root, "trailer", metadata.TrailerUrl);
        AddIfNotEmpty(root, "year", metadata.Year?.ToString(CultureInfo.InvariantCulture));
        AddIfNotEmpty(root, "premiered", metadata.Premiered?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        AddIfNotEmpty(root, "runtime", metadata.RuntimeMinutes?.ToString(CultureInfo.InvariantCulture));

        var mpaa = BuildMpaa(metadata);
        AddIfNotEmpty(root, "mpaa", mpaa);

        if (metadata.ImdbRating is { } rating)
        {
            var ratingElement = new XElement("rating",
                new XAttribute("name", "imdb"),
                new XAttribute("max", "10"),
                new XAttribute("default", "true"),
                new XElement("value", rating.ToString("0.0#", CultureInfo.InvariantCulture)));
            if (metadata.ImdbVotes is > 0)
            {
                ratingElement.Add(new XElement("votes", metadata.ImdbVotes.Value.ToString(CultureInfo.InvariantCulture)));
            }

            root.Add(new XElement("ratings", ratingElement));
        }

        foreach (var genre in metadata.Genres.Select(Clean).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            root.Add(new XElement("genre", genre));
        }

        foreach (var director in DirectorNames(metadata))
        {
            root.Add(new XElement("director", director));
        }

        foreach (var writer in WriterNames(metadata))
        {
            root.Add(new XElement("credits", writer));
        }

        var order = 0;
        foreach (var (actor, character) in ActorEntries(metadata))
        {
            var actorElement = new XElement("actor", new XElement("name", actor));
            if (!string.IsNullOrWhiteSpace(character))
            {
                actorElement.Add(new XElement("role", character));
            }

            actorElement.Add(new XElement("order", order.ToString(CultureInfo.InvariantCulture)));
            root.Add(actorElement);
            order++;
        }

        foreach (var country in SplitPeople(metadata.Country))
        {
            root.Add(new XElement("country", country));
        }

        foreach (var language in SplitPeople(metadata.Language))
        {
            root.Add(new XElement("language", language));
        }

        if (!string.IsNullOrWhiteSpace(metadata.ImdbId))
        {
            root.Add(new XElement("uniqueid",
                new XAttribute("type", "imdb"),
                new XAttribute("default", "true"),
                metadata.ImdbId.Trim()));
            // Legacy readers still look at <id>. Plex prefers <uniqueid>, Jellyfin accepts either.
            root.Add(new XElement("id", metadata.ImdbId.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(metadata.TmdbId))
        {
            root.Add(new XElement("uniqueid",
                new XAttribute("type", "tmdb"),
                new XAttribute("default", string.IsNullOrWhiteSpace(metadata.ImdbId) ? "true" : "false"),
                metadata.TmdbId.Trim()));
        }

        var document = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            CloseOutput = false
        }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    public static MovieMetadata? ParseFile(string nfoPath)
    {
        if (!File.Exists(nfoPath))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(nfoPath);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            });
            var document = XDocument.Load(reader);
            return Parse(document);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static MovieMetadata? Parse(XDocument document)
    {
        var root = document.Root;
        if (root is null || !root.Name.LocalName.Equals("movie", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var title = ChildValue(root, "title") ?? ChildValue(root, "localtitle") ?? ChildValue(root, "name");
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var directors = CollectPeople(root, "director");
        var writers = CollectPeople(root, "credits");
        if (writers.Count == 0)
        {
            writers = CollectPeople(root, "writer");
        }

        var actorEntries = new List<(string Name, string? Character, int? Order)>();
        var position = 0;
        foreach (var element in root.Elements().Where(e => e.Name.LocalName.Equals("actor", StringComparison.OrdinalIgnoreCase)))
        {
            var name = PersonNames.Clean(ChildValue(element, "name") ?? element.Value);
            if (name.Length > 0 && !name.Equals("N/A", StringComparison.OrdinalIgnoreCase))
            {
                var character = PersonNames.Clean(ChildValue(element, "role") ?? ChildValue(element, "character"));
                var actorOrder = ParseInt(ChildValue(element, "order")) ?? position;
                actorEntries.Add((name, character.Length == 0 ? null : character, actorOrder));
            }

            position++;
        }

        var credits = new List<PersonCredit>();
        foreach (var director in directors)
        {
            PersonNames.Merge(credits, new PersonCredit(director, CreditRole.Director));
        }

        foreach (var writer in writers)
        {
            PersonNames.Merge(credits, new PersonCredit(writer, CreditRole.Writer));
        }

        foreach (var actor in actorEntries)
        {
            PersonNames.Merge(credits, new PersonCredit(actor.Name, CreditRole.Actor, actor.Character, actor.Order));
        }

        var metadata = new MovieMetadata
        {
            Title = title,
            OriginalTitle = ChildValue(root, "originaltitle"),
            Plot = ChildValue(root, "plot") ?? ChildValue(root, "review"),
            Tagline = ChildValue(root, "tagline"),
            Year = ParseYear(ChildValue(root, "year")),
            Premiered = ParseDate(ChildValue(root, "premiered") ?? ChildValue(root, "releasedate") ?? ChildValue(root, "aired")),
            RuntimeMinutes = ParseRuntime(ChildValue(root, "runtime")),
            RatedRaw = ChildValue(root, "mpaa") ?? ChildValue(root, "rated") ?? ChildValue(root, "customrating"),
            Director = JoinNames(directors),
            Writers = JoinNames(writers),
            Actors = JoinNames(actorEntries.Select(a => a.Name)),
            Language = JoinChildren(root, "language"),
            Country = JoinChildren(root, "country"),
            ImdbId = ParseImdbId(root),
            TmdbId = ParseTmdbId(root),
            TrailerUrl = ChildValue(root, "trailer"),
            Credits = credits
        };

        metadata.ParentalRating = ParentalRatings.Normalize(metadata.RatedRaw);
        if (metadata.Year is null && metadata.Premiered is { } premiered)
        {
            metadata.Year = premiered.Year;
        }

        metadata.Genres = root.Elements()
            .Where(e => e.Name.LocalName.Equals("genre", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Value.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var (rating, votes) = ParseRating(root);
        metadata.ImdbRating = rating;
        metadata.ImdbVotes = votes;

        return metadata;
    }

    private static (double? Rating, int? Votes) ParseRating(XElement root)
    {
        var ratings = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("ratings", StringComparison.OrdinalIgnoreCase));
        if (ratings is not null)
        {
            var entries = ratings.Elements()
                .Where(e => e.Name.LocalName.Equals("rating", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var imdb = entries.FirstOrDefault(e =>
                string.Equals((string?)e.Attribute("name"), "imdb", StringComparison.OrdinalIgnoreCase));

            var selected = imdb ?? entries.FirstOrDefault();
            if (selected is not null)
            {
                var rating = ParseDouble(ChildValue(selected, "value") ?? selected.Value);
                var votes = ParseInt(ChildValue(selected, "votes") ?? ChildValue(ratings, "votes"));
                return (rating, votes);
            }
        }

        // Older Jellyfin/Emby/Kodi NFOs use a single scalar <rating> element.
        return (ParseDouble(ChildValue(root, "rating")), ParseInt(ChildValue(root, "votes")));
    }

    private static string? ParseImdbId(XElement root)
    {
        foreach (var unique in root.Elements().Where(e => e.Name.LocalName.Equals("uniqueid", StringComparison.OrdinalIgnoreCase)))
        {
            var type = (string?)unique.Attribute("type");
            if (string.Equals(type, "imdb", StringComparison.OrdinalIgnoreCase) && LooksLikeImdbId(unique.Value))
            {
                return unique.Value.Trim();
            }
        }

        foreach (var name in new[] { "imdbid", "imdb_id", "id" })
        {
            var value = ChildValue(root, name);
            if (LooksLikeImdbId(value))
            {
                return value!.Trim();
            }
        }

        var match = Regex.Match(root.ToString(), @"tt\d{7,10}");
        return match.Success ? match.Value : null;
    }

    private static bool LooksLikeImdbId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Regex.IsMatch(value.Trim(), @"^tt\d{5,12}$", RegexOptions.IgnoreCase);

    private static string? ParseTmdbId(XElement root)
    {
        foreach (var unique in root.Elements().Where(e => e.Name.LocalName.Equals("uniqueid", StringComparison.OrdinalIgnoreCase)))
        {
            var type = (string?)unique.Attribute("type");
            if (string.Equals(type, "tmdb", StringComparison.OrdinalIgnoreCase))
            {
                var value = unique.Value.Trim();
                if (value.Length > 0 && value.All(char.IsAsciiDigit))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static void AddIfNotEmpty(XElement parent, string name, string? value)
    {
        var clean = Clean(value);
        if (clean.Length > 0)
        {
            parent.Add(new XElement(name, clean));
        }
    }

    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var withoutInvalidChars = new string(value.Where(XmlConvert.IsXmlChar).ToArray());
        return Regex.Replace(withoutInvalidChars, @"\s+", " ").Trim();
    }

    private static IEnumerable<string> DirectorNames(MovieMetadata metadata)
    {
        var names = metadata.Credits
            .Where(c => c.Role == CreditRole.Director)
            .Select(c => Clean(c.Name))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return names.Count > 0 ? names : SplitPeople(metadata.Director);
    }

    private static IEnumerable<string> WriterNames(MovieMetadata metadata)
    {
        var names = metadata.Credits
            .Where(c => c.Role == CreditRole.Writer)
            .Select(c => Clean(c.Name))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return names.Count > 0 ? names : SplitPeople(metadata.Writers);
    }

    /// <summary>Cast in billing order with characters when the credits carry them, else the plain actor list.</summary>
    private static IEnumerable<(string Name, string? Character)> ActorEntries(MovieMetadata metadata)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(string Name, string? Character)>();
        foreach (var credit in metadata.Credits
                     .Where(c => c.Role == CreditRole.Actor)
                     .OrderBy(c => c.Order ?? int.MaxValue))
        {
            var name = Clean(credit.Name);
            if (name.Length == 0 || !seen.Add(name))
            {
                continue;
            }

            var character = Clean(credit.Character);
            entries.Add((name, character.Length == 0 ? null : character));
        }

        if (entries.Count > 0)
        {
            return entries;
        }

        return SplitPeople(metadata.Actors).Select(name => (name, (string?)null));
    }

    private static List<string> CollectPeople(XElement root, string localName)
    {
        var names = new List<string>();
        foreach (var element in root.Elements().Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var name in PersonNames.Split(element.Value))
            {
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    private static string? JoinNames(IEnumerable<string> names)
    {
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        return list.Count == 0 ? null : string.Join(", ", list);
    }

    private static IEnumerable<string> SplitPeople(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            yield break;
        }

        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var clean = Clean(part);
            if (clean.Length > 0)
            {
                yield return clean;
            }
        }
    }

    private static string? BuildMpaa(MovieMetadata metadata)
    {
        if (metadata.ParentalRating == ParentalRating.Unknown)
        {
            return null;
        }

        var raw = metadata.RatedRaw?.Trim();
        if (!string.IsNullOrWhiteSpace(raw) && !raw.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        return metadata.ParentalRating == ParentalRating.Unrated ? "Not Rated" : metadata.ParentalRating.ToDisplayName();
    }

    private static string? ChildValue(XElement parent, string localName) =>
        parent.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?
            .Value.Trim();

    private static string? JoinChildren(XElement parent, string localName)
    {
        var values = parent.Elements()
            .Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Value.Trim())
            .Where(v => v.Length > 0)
            .ToList();
        return values.Count == 0 ? null : string.Join(", ", values);
    }

    private static int? ParseYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var match = Regex.Match(value, @"\b(18|19|20)\d{2}\b");
        return match.Success && int.TryParse(match.Value, out var year) ? year : null;
    }

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var span = value.AsSpan().Trim();
        if (DateOnly.TryParseExact(span, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        return DateOnly.TryParse(span, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
    }

    private static int? ParseRuntime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
        {
            return minutes;
        }

        var match = Regex.Match(value, @"(\d+)\s*min", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out minutes) ? minutes : null;
    }

    private static double? ParseDouble(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var slash = trimmed.IndexOf('/');
        if (slash > 0)
        {
            trimmed = trimmed[..slash];
        }

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number >= 0
            ? number
            : null;
    }

    private static int? ParseInt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = new string(value.Where(char.IsDigit).ToArray());
        return digits.Length > 0 && int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }
}
