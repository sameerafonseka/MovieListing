using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MovieListing.Core.Services;
using MovieListing.Core.Utilities;

namespace MovieListing.Desktop.Services;

/// <summary>
/// Streams a film's video file to the BlazorWebView in-process, mirroring the web host's
/// /videos/{id} endpoint including HTTP range responses so the in-app player can seek.
/// </summary>
public sealed class VideoRequestHandler
{
    private readonly IServiceProvider _services;
    private readonly ILogger<VideoRequestHandler> _logger;

    public VideoRequestHandler(IServiceProvider services)
    {
        _services = services;
        _logger = services.GetService<ILogger<VideoRequestHandler>>() ?? NullLogger<VideoRequestHandler>.Instance;
    }

    public void Handle(WebViewWebResourceRequestedEventArgs e)
    {
        if (!e.Uri.Host.Equals(DesktopVideoStreamUrlProvider.Host, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        e.Handled = true;

        var path = e.Uri.AbsolutePath;
        var idText = Path.GetFileNameWithoutExtension(path);
        if (!path.StartsWith("/videos/", StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(idText, out var movieId))
        {
            e.SetResponse(404, "Not Found");
            return;
        }

        try
        {
            string? videoPath;
            using (var scope = _services.CreateScope())
            {
                var catalog = scope.ServiceProvider.GetRequiredService<IMovieCatalogService>();
                var movie = catalog.GetMovieAsync(movieId).GetAwaiter().GetResult();
                videoPath = movie is null ? null : VideoFiles.ResolvePlayablePath(movie.FolderPath, movie.VideoFilePath);
            }

            if (videoPath is null)
            {
                e.SetResponse(404, "Not Found");
                return;
            }

            var totalLength = new FileInfo(videoPath).Length;
            if (totalLength <= 0)
            {
                e.SetResponse(404, "Not Found");
                return;
            }

            var contentType = VideoFiles.GetContentType(videoPath);
            var rangeHeader = GetHeader(e.Headers, "Range");
            if (!string.IsNullOrWhiteSpace(rangeHeader))
            {
                if (!VideoFiles.TryParseRange(rangeHeader, totalLength, out var range))
                {
                    var invalidHeaders = new Dictionary<string, string>
                    {
                        ["Content-Type"] = contentType,
                        ["Accept-Ranges"] = "bytes",
                        ["Content-Range"] = $"bytes */{totalLength}",
                        ["Content-Length"] = "0"
                    };
                    e.SetResponse(416, "Range Not Satisfiable", invalidHeaders, Stream.Null);
                    return;
                }

                var length = range.Length;
                var partialHeaders = new Dictionary<string, string>
                {
                    ["Content-Type"] = contentType,
                    ["Accept-Ranges"] = "bytes",
                    ["Content-Length"] = length.ToString(CultureInfo.InvariantCulture),
                    ["Content-Range"] = $"bytes {range.Start}-{range.End}/{totalLength}",
                    ["Cache-Control"] = "no-store"
                };
                e.SetResponse(206, "Partial Content", partialHeaders, OpenStream(videoPath, range.Start, length));
                return;
            }

            var fullHeaders = new Dictionary<string, string>
            {
                ["Content-Type"] = contentType,
                ["Accept-Ranges"] = "bytes",
                ["Content-Length"] = totalLength.ToString(CultureInfo.InvariantCulture),
                ["Cache-Control"] = "no-store"
            };
            e.SetResponse(200, "OK", fullHeaders, OpenStream(videoPath, 0, totalLength));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not stream the video for movie {MovieId}.", movieId);
            e.SetResponse(404, "Not Found");
        }
    }

    private static string? GetHeader(IReadOnlyDictionary<string, string> headers, string name)
    {
        if (headers.TryGetValue(name, out var value))
        {
            return value;
        }

        foreach (var pair in headers)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static Stream OpenStream(string videoPath, long offset, long length)
    {
        var stream = new FileStream(
            videoPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0)
        {
            stream.Seek(offset, SeekOrigin.Begin);
        }

        return new BoundedReadStream(stream, length);
    }

    /// <summary>Limits reads to one requested byte range and closes the underlying file when disposed.</summary>
    private sealed class BoundedReadStream : Stream
    {
        private readonly Stream _inner;
        private long _remaining;

        public BoundedReadStream(Stream inner, long length)
        {
            _inner = inner;
            _remaining = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var read = _inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
            _remaining -= read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var read = await _inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
