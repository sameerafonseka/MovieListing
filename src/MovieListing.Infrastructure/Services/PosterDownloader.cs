namespace MovieListing.Infrastructure.Services;

public sealed record DownloadedPoster(byte[] Bytes, string Extension);

public sealed class PosterDownloadException(string message, Exception? innerException = null) : Exception(message, innerException);

public sealed class PosterDownloader(HttpClient http)
{
    public const int MaxPosterBytes = 20 * 1024 * 1024;

    public async Task<DownloadedPoster> DownloadAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new PosterDownloadException("The poster URL is not a valid web address.");
        }

        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PosterDownloadException("The poster download timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new PosterDownloadException("The poster could not be downloaded.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new PosterDownloadException($"The poster server returned HTTP {(int)response.StatusCode}.");
            }

            if (response.Content.Headers.ContentLength is > MaxPosterBytes)
            {
                throw new PosterDownloadException("The poster image is larger than 20 MB.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + read > MaxPosterBytes)
                {
                    throw new PosterDownloadException("The poster image is larger than 20 MB.");
                }

                memory.Write(buffer, 0, read);
            }

            var bytes = memory.ToArray();
            if (bytes.Length < 16)
            {
                throw new PosterDownloadException("The poster image was empty.");
            }

            // Only formats accepted by both Plex and Jellyfin are stored.
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            {
                return new DownloadedPoster(PreparePoster(bytes, ".jpg", uri), ".jpg");
            }

            if (bytes.Length >= 8 &&
                bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            {
                return new DownloadedPoster(PreparePoster(bytes, ".png", uri), ".png");
            }

            throw new PosterDownloadException("The poster was not a JPEG or PNG image.");
        }
    }

    private static byte[] PreparePoster(byte[] bytes, string extension, Uri sourceUri)
    {
        if (OperatingSystem.IsWindows() && IsFilmsLkUri(sourceUri))
        {
            return FilmsLkPosterCropper.CropFooterIfPresent(bytes, extension);
        }

        return bytes;
    }

    private static bool IsFilmsLkUri(Uri uri) =>
        uri.Host.Equals("films.lk", StringComparison.OrdinalIgnoreCase) ||
        uri.Host.Equals("www.films.lk", StringComparison.OrdinalIgnoreCase);
}
