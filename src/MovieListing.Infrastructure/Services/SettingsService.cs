using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using MovieListing.Core.Models;
using MovieListing.Core.Services;

namespace MovieListing.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class SettingsService : ISettingsService
{
    private static readonly byte[] OmdbEntropy = "MovieListing.OMDb.v1"u8.ToArray();
    private static readonly byte[] TmdbEntropy = "MovieListing.TMDB.v1"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly MovieListingOptions _options;
    private readonly ILogger<SettingsService> _logger;
    private readonly string _settingsPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SettingsService(MovieListingOptions options, ILogger<SettingsService> logger)
    {
        _options = options;
        _logger = logger;
        AppDataDirectory = Path.GetFullPath(options.AppDataDirectory);
        Directory.CreateDirectory(AppDataDirectory);
        DatabasePath = Path.Combine(AppDataDirectory, "catalog.db");
        _settingsPath = Path.Combine(AppDataDirectory, "settings.json");
    }

    public string AppDataDirectory { get; }
    public string DatabasePath { get; }
    public string? DefaultLibraryPath => string.IsNullOrWhiteSpace(_options.DefaultLibraryPath) ? null : _options.DefaultLibraryPath;

    public async Task<OmdbKeyState> GetOmdbKeyStateAsync(CancellationToken ct = default)
    {
        var key = await GetOmdbApiKeyAsync(ct).ConfigureAwait(false);
        return new OmdbKeyState(!string.IsNullOrWhiteSpace(key), Mask(key));
    }

    public async Task<string?> GetOmdbApiKeyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = ReadFile();
            return Unprotect(file?.ApiKeyProtected, OmdbEntropy, "OMDb API key");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveOmdbApiKeyAsync(string? apiKey, CancellationToken ct = default)
    {
        ValidateNoControlCharacters(apiKey, nameof(apiKey));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = ReadFile() ?? new SettingsFile();
            file.ApiKeyProtected = Protect(apiKey, OmdbEntropy);
            await WriteFileAsync(file, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TmdbKeyState> GetTmdbKeyStateAsync(CancellationToken ct = default)
    {
        var credential = await GetTmdbCredentialAsync(ct).ConfigureAwait(false);
        return new TmdbKeyState(!string.IsNullOrWhiteSpace(credential), Mask(credential));
    }

    public async Task<string?> GetTmdbCredentialAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = ReadFile();
            return Unprotect(file?.TmdbCredentialProtected, TmdbEntropy, "TMDB credential");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveTmdbCredentialAsync(string? credential, CancellationToken ct = default)
    {
        ValidateNoControlCharacters(credential, nameof(credential));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = ReadFile() ?? new SettingsFile();
            file.TmdbCredentialProtected = Protect(credential, TmdbEntropy);
            await WriteFileAsync(file, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PlaybackMode> GetPlaybackModeAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return ReadFile()?.PlaybackMode ?? PlaybackMode.InBrowser;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SavePlaybackModeAsync(PlaybackMode mode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = ReadFile() ?? new SettingsFile();
            file.PlaybackMode = mode;
            await WriteFileAsync(file, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void ValidateNoControlCharacters(string? value, string parameterName)
    {
        if (value is not null && value.Any(char.IsControl))
        {
            throw new ArgumentException("The API key contains characters that are not allowed.", parameterName);
        }
    }

    private static string? Mask(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var suffix = trimmed.Length >= 4 ? trimmed[^4..] : string.Empty;
        return $"••••••••{suffix}";
    }

    private static string? Protect(string? value, byte[] entropy)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(trimmed), entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    private string? Unprotect(string? protectedValue, byte[] entropy, string label)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return null;
        }

        try
        {
            var protectedBytes = Convert.FromBase64String(protectedValue);
            var keyBytes = ProtectedData.Unprotect(protectedBytes, entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(keyBytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            _logger.LogWarning(ex, "The saved {Label} could not be decrypted for the current Windows user.", label);
            return null;
        }
    }

    private async Task WriteFileAsync(SettingsFile file, CancellationToken ct)
    {
        Directory.CreateDirectory(AppDataDirectory);
        var temp = _settingsPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(file, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);
            File.Move(temp, _settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private SettingsFile? ReadFile()
    {
        if (!File.Exists(_settingsPath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(_settingsPath), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _logger.LogWarning(ex, "Could not read {SettingsPath}; treating saved API keys as not configured.", _settingsPath);
            return null;
        }
    }

    private sealed class SettingsFile
    {
        public string? ApiKeyProtected { get; set; }
        public string? TmdbCredentialProtected { get; set; }
        public PlaybackMode? PlaybackMode { get; set; }
    }
}
