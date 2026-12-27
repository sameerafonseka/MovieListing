using MovieListing.Core.Models;

namespace MovieListing.Core.Utilities;

/// <summary>A single inclusive byte range requested with an HTTP Range header.</summary>
public readonly record struct ByteRange(long Start, long End)
{
    public long Length => End - Start + 1;
}

/// <summary>File validation, MIME types and byte-range parsing shared by the video streaming hosts.</summary>
public static class VideoFiles
{
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "video/mp4",
        [".m4v"] = "video/mp4",
        [".webm"] = "video/webm",
        [".mov"] = "video/quicktime",
        [".mkv"] = "video/x-matroska",
        [".avi"] = "video/x-msvideo",
        [".wmv"] = "video/x-ms-wmv",
        [".mpg"] = "video/mpeg",
        [".mpeg"] = "video/mpeg",
        [".ts"] = "video/mp2t",
        [".ogv"] = "video/ogg"
    };

    /// <summary>Containers browsers can usually decode themselves (the codecs inside can still be unsupported).</summary>
    private static readonly HashSet<string> BrowserPlayableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".webm", ".mov"
    };

    public static string GetContentType(string videoFilePath)
    {
        var extension = Path.GetExtension(videoFilePath);
        return ContentTypes.TryGetValue(extension, out var contentType) ? contentType : "application/octet-stream";
    }

    public static bool IsBrowserPlayable(string videoFilePath) =>
        BrowserPlayableExtensions.Contains(Path.GetExtension(videoFilePath));

    /// <summary>
    /// Resolves the saved video path only when it is a known video extension inside the film folder and still exists.
    /// Returns null otherwise, so streaming endpoints never expose arbitrary files.
    /// </summary>
    public static string? ResolvePlayablePath(string folderPath, string videoFilePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folderPath) || string.IsNullOrWhiteSpace(videoFilePath))
            {
                return null;
            }

            var folder = Path.GetFullPath(folderPath);
            var folderPrefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
            var video = Path.GetFullPath(videoFilePath);
            if (!video.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!FileConventions.VideoExtensions.Contains(Path.GetExtension(video), StringComparer.OrdinalIgnoreCase))
            {
                return null;
            }

            return File.Exists(video) ? video : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses a single HTTP byte range ("bytes=start-end", "bytes=start-", "bytes=-suffix") for a file of the given length.
    /// Returns false when the header is malformed or the range cannot be satisfied.
    /// </summary>
    public static bool TryParseRange(string? rangeHeader, long totalLength, out ByteRange range)
    {
        range = default;
        if (totalLength <= 0 || string.IsNullOrWhiteSpace(rangeHeader))
        {
            return false;
        }

        var text = rangeHeader.Trim();
        if (!text.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = text["bytes=".Length..].Trim();
        if (spec.Length == 0 || spec.Contains(','))
        {
            return false;
        }

        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var startText = spec[..dash].Trim();
        var endText = spec[(dash + 1)..].Trim();

        if (startText.Length == 0)
        {
            // "bytes=-N": the final N bytes.
            if (!long.TryParse(endText, out var suffix) || suffix <= 0)
            {
                return false;
            }

            var start = Math.Max(0, totalLength - suffix);
            range = new ByteRange(start, totalLength - 1);
            return true;
        }

        if (!long.TryParse(startText, out var first) || first < 0 || first >= totalLength)
        {
            return false;
        }

        if (endText.Length == 0)
        {
            range = new ByteRange(first, totalLength - 1);
            return true;
        }

        if (!long.TryParse(endText, out var last) || last < first)
        {
            return false;
        }

        range = new ByteRange(first, Math.Min(last, totalLength - 1));
        return true;
    }
}
