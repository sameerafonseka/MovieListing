using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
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

    [Fact]
    public async Task Saved_Keys_Are_Portable_Between_Hosts_Sharing_The_App_Data_Folder()
    {
        using var temp = new TempDirectory();
        var windowsHost = CreateService(temp, out var appData);
        await windowsHost.SaveOmdbApiKeyAsync("omdb-secret");
        await windowsHost.SaveTmdbCredentialAsync("tmdb-secret");

        // A second process (for example the Linux container) sees the same files and key.
        var containerHost = CreateService(temp, out _);

        Assert.Equal("omdb-secret", await containerHost.GetOmdbApiKeyAsync());
        Assert.Equal("tmdb-secret", await containerHost.GetTmdbCredentialAsync());
        Assert.True(File.Exists(Path.Combine(appData, PortableSecretProtector.KeyFileName)));
        var json = await File.ReadAllTextAsync(Path.Combine(appData, "settings.json"));
        Assert.DoesNotContain("omdb-secret", json);
        Assert.DoesNotContain("tmdb-secret", json);
        Assert.Contains("\"v1.", json);
    }

    [Fact]
    public async Task Legacy_Dpapi_Keys_Are_Migrated_To_Portable_Encryption()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var appData = Path.Combine(temp.Path, "appdata");
        Directory.CreateDirectory(appData);
        var legacy = Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes("legacy-omdb"),
            Encoding.UTF8.GetBytes("MovieListing.OMDb.v1"),
            DataProtectionScope.CurrentUser));
        await File.WriteAllTextAsync(
            Path.Combine(appData, "settings.json"),
            $$"""{"apiKeyProtected":"{{legacy}}"}""");

        var settings = new SettingsService(new MovieListingOptions { AppDataDirectory = appData }, NullLogger<SettingsService>.Instance);

        Assert.Equal("legacy-omdb", await settings.GetOmdbApiKeyAsync());

        var migrated = await File.ReadAllTextAsync(Path.Combine(appData, "settings.json"));
        Assert.DoesNotContain(legacy, migrated);
        Assert.Contains("\"v1.", migrated);
        Assert.Equal("legacy-omdb", await CreateService(temp, out _).GetOmdbApiKeyAsync());
    }
}
