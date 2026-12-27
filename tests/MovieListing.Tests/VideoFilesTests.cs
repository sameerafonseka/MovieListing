using MovieListing.Core.Utilities;

namespace MovieListing.Tests;

public class VideoFilesTests
{
    [Fact]
    public void ResolvePlayablePath_Accepts_Existing_Video_Inside_Film_Folder()
    {
        using var temp = new TempDirectory();
        var folder = Path.Combine(temp.Path, "Film (2025)");
        Directory.CreateDirectory(folder);
        var video = Path.Combine(folder, "Film.2025.mp4");
        File.WriteAllBytes(video, new byte[16]);

        var resolved = VideoFiles.ResolvePlayablePath(folder, video);

        Assert.Equal(Path.GetFullPath(video), resolved, ignoreCase: true);
    }

    [Fact]
    public void ResolvePlayablePath_Rejects_Missing_Files_Wrong_Extensions_And_Paths_Outside_The_Folder()
    {
        using var temp = new TempDirectory();
        var folder = Path.Combine(temp.Path, "Film (2025)");
        var otherFolder = Path.Combine(temp.Path, "Other");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(otherFolder);

        var missing = Path.Combine(folder, "Missing.2025.mp4");
        var text = Path.Combine(folder, "notes.txt");
        File.WriteAllText(text, "hello");
        var outside = Path.Combine(otherFolder, "Outside.2025.mp4");
        File.WriteAllBytes(outside, new byte[16]);

        Assert.Null(VideoFiles.ResolvePlayablePath(folder, missing));
        Assert.Null(VideoFiles.ResolvePlayablePath(folder, text));
        Assert.Null(VideoFiles.ResolvePlayablePath(folder, outside));
        Assert.Null(VideoFiles.ResolvePlayablePath("", outside));
        Assert.Null(VideoFiles.ResolvePlayablePath(folder, ""));
    }

    [Theory]
    [InlineData("movie.mp4", "video/mp4")]
    [InlineData("movie.M4V", "video/mp4")]
    [InlineData("movie.webm", "video/webm")]
    [InlineData("movie.mkv", "video/x-matroska")]
    [InlineData("movie.avi", "video/x-msvideo")]
    [InlineData("movie.ts", "video/mp2t")]
    [InlineData("movie.unknown", "application/octet-stream")]
    public void GetContentType_Maps_Video_Extensions(string fileName, string expected)
    {
        Assert.Equal(expected, VideoFiles.GetContentType(fileName));
    }

    [Theory]
    [InlineData("movie.mp4", true)]
    [InlineData("movie.m4v", true)]
    [InlineData("movie.webm", true)]
    [InlineData("movie.mov", true)]
    [InlineData("movie.mkv", false)]
    [InlineData("movie.avi", false)]
    [InlineData("movie.wmv", false)]
    [InlineData("movie.ts", false)]
    public void IsBrowserPlayable_Only_Allows_Browser_Containers(string fileName, bool expected)
    {
        Assert.Equal(expected, VideoFiles.IsBrowserPlayable(fileName));
    }

    [Theory]
    [InlineData("bytes=0-99", 500, 0, 99)]
    [InlineData("bytes=100-", 500, 100, 499)]
    [InlineData("bytes=-100", 500, 400, 499)]
    [InlineData("bytes=450-999", 500, 450, 499)]
    [InlineData("bytes=-9999", 500, 0, 499)]
    [InlineData("BYTES= 10 - 20 ", 500, 10, 20)]
    [InlineData("bytes=499-499", 500, 499, 499)]
    public void TryParseRange_Accepts_Valid_Single_Ranges(string header, long length, long expectedStart, long expectedEnd)
    {
        var parsed = VideoFiles.TryParseRange(header, length, out var range);

        Assert.True(parsed);
        Assert.Equal(expectedStart, range.Start);
        Assert.Equal(expectedEnd, range.End);
        Assert.Equal(expectedEnd - expectedStart + 1, range.Length);
    }

    [Theory]
    [InlineData(null, 500)]
    [InlineData("", 500)]
    [InlineData("items=0-10", 500)]
    [InlineData("bytes=", 500)]
    [InlineData("bytes=abc-def", 500)]
    [InlineData("bytes=500-", 500)]
    [InlineData("bytes=10-5", 500)]
    [InlineData("bytes=-0", 500)]
    [InlineData("bytes=0-10,20-30", 500)]
    [InlineData("bytes=0-10", 0)]
    public void TryParseRange_Rejects_Malformed_Or_Unsatisfiable_Ranges(string? header, long length)
    {
        Assert.False(VideoFiles.TryParseRange(header, length, out _));
    }
}
