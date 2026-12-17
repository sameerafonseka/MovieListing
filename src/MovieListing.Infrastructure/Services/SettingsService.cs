using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MovieListing.Core.Models;
using MovieListing.Core.Services;

namespace MovieListing.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class SettingsService : ISettingsService
{
    private static readonly byte[] Entropy = "MovieListing.OMDb.v1"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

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
        if (string.IsNullOrWhiteSpace(key))
        {
            return new OmdbKeyState(false, null);
        }

        var suffix = key.Length >= 4 ? key[^4..] : string.Empty;
        return new OmdbKeyState(true, $"••••••••{suffix}");
    }

    public async Task<string?> GetOmdbApiKeyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = ReadFile();
            if (file is null || string.IsNullOrWhiteSpace(file.ApiKeyProtected))
            {
                return null;
            }

            try
            {
                var protectedBytes = Convert.FromBase64String(file.ApiKeyProtected);
                var keyBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(keyBytes);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                _logger.LogWarning(ex, "The saved OMDb API key could not be decrypted for the current Windows user.");
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveOmdbApiKeyAsync(string? apiKey, CancellationToken ct = default)
    {
        if (apiKey is not null && apiKey.Any(char.IsControl))
        {
            throw new ArgumentException("The API key contains characters that are not allowed.", nameof(apiKey));
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var trimmed = apiKey?.Trim();
            var file = new SettingsFile();
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(trimmed), Entropy, DataProtectionScope.CurrentUser);
                file.ApiKeyProtected = Convert.ToBase64String(protectedBytes);
            }

            Directory.CreateDirectory(AppDataDirectory);
            var temp = _settingsPath + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(file, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);
            File.Move(temp, _settingsPath, overwrite: true);
        }
        finally
        {
            _gate.Release();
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
            _logger.LogWarning(ex, "Could not read {SettingsPath}; treating the OMDb key as not configured.", _settingsPath);
            return null;
        }
    }

    private sealed class SettingsFile
    {
        public string? ApiKeyProtected { get; set; }
    }
}
