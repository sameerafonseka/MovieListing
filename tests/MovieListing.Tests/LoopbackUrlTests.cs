using MovieListing.WebHost;

namespace MovieListing.Tests;

public class LoopbackUrlTests
{
    [Theory]
    [InlineData(null, "http://127.0.0.1:5187/")]
    [InlineData("", "http://127.0.0.1:5187/")]
    [InlineData("  http://127.0.0.1:5187  ", "http://127.0.0.1:5187/")]
    [InlineData("http://127.0.0.1:6000", "http://127.0.0.1:6000/")]
    [InlineData("http://127.0.0.1:6000/", "http://127.0.0.1:6000/")]
    [InlineData("http://localhost:5187", "http://localhost:5187/")]
    [InlineData("http://[::1]:5187", "http://[::1]:5187/")]
    [InlineData("https://127.0.0.1:5443", "https://127.0.0.1:5443/")]
    public void NormalizeKeepsLoopbackAddresses(string? configured, string expected)
    {
        Assert.Equal(expected, LoopbackUrl.NormalizeString(configured));
    }

    [Theory]
    [InlineData("http://0.0.0.0:5187")]
    [InlineData("http://192.168.1.20:5187")]
    [InlineData("http://*:5187")]
    [InlineData("http://example.com:5187")]
    [InlineData("http://127.0.0.1:5187;http://127.0.0.1:5188")]
    [InlineData("http://127.0.0.1:5187/movies")]
    [InlineData("http://user:secret@127.0.0.1:5187")]
    [InlineData("ftp://127.0.0.1:5187")]
    [InlineData("not a url")]
    public void NormalizeRejectsNonLoopbackOrComplexAddresses(string configured)
    {
        Assert.Throws<FormatException>(() => LoopbackUrl.Normalize(configured));
    }
}
