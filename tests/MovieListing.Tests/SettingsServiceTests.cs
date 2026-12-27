using System.Runtime.Versioning;
using Microsoft.Extensions.Logging.Abstractions;
using MovieListing.Core.Models;
using MovieListing.Infrastructure;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Tests;

[SupportedOSPlatform("windows")]
public class SettingsServiceTests
{
    private static SettingsService CreateService(TempDirectory temp, out string appData)
    {
        appData = Path.Combine(temp.Path, "appdata");
        var options = new MovieListingOptions { AppDataDirectory = appData };
        return new SettingsService(options, NullLogger<SettingsService>.Instance);
    }

    [Fact]
    public async Task Playback_Defaults_To_InBrowser_When_Not_Configured()
    {
        using var temp = new TempDirectory();
        var settings = CreateService(temp, out _);

        Assert.Equal(PlaybackMode.InBrowser, await settings.GetPlaybackModeAsync());
    }

    [Fact]
    public async Task Playback_Mode_Is_Saved_And_Api_Keys_Are_Preserved()
    {
        using var temp = new TempDirectory();
        var settings = CreateService(temp, out var appData);
        await settings.SaveOmdbApiKeyAsync("omdb-secret");
        await settings.SaveTmdbCredentialAsync("tmdb-secret");

        await settings.SavePlaybackModeAsync(PlaybackMode.DefaultPlayer);

        Assert.Equal(PlaybackMode.DefaultPlayer, await settings.GetPlaybackModeAsync());
        Assert.Equal("omdb-secret", await settings.GetOmdbApiKeyAsync());
        Assert.Equal("tmdb-secret", await settings.GetTmdbCredentialAsync());
        var json = await File.ReadAllTextAsync(Path.Combine(appData, "settings.json"));
        Assert.Contains("\"DefaultPlayer\"", json);

        await settings.SavePlaybackModeAsync(PlaybackMode.InBrowser);

        Assert.Equal(PlaybackMode.InBrowser, await settings.GetPlaybackModeAsync());
        Assert.Equal("omdb-secret", await settings.GetOmdbApiKeyAsync());
    }
}
