using MovieListing.Core.Models;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

public class FileSystemServiceTests
{
    [Fact]
    public async Task OpenVideo_Returns_Missing_When_File_Does_Not_Exist()
    {
        using var temp = new TempDirectory();
        var service = new FileSystemService();

        var result = await service.OpenVideoAsync(Path.Combine(temp.Path, "Gone (2025)", "Gone.2025.mp4"));

        Assert.Equal(VideoOpenResult.Missing, result);
    }

    [Fact]
    public async Task OpenVideo_Returns_Missing_For_Blank_Path()
    {
        var service = new FileSystemService();

        Assert.Equal(VideoOpenResult.Missing, await service.OpenVideoAsync(""));
        Assert.Equal(VideoOpenResult.Missing, await service.OpenVideoAsync("   "));
    }

    [Fact]
    public async Task OpenVideo_Refuses_Non_Video_Files_Without_Launching_Them()
    {
        using var temp = new TempDirectory();
        var notAVideo = Path.Combine(temp.Path, "notes.txt");
        await File.WriteAllTextAsync(notAVideo, "hello");
        var service = new FileSystemService();

        var result = await service.OpenVideoAsync(notAVideo);

        Assert.Equal(VideoOpenResult.Failed, result);
    }
}
