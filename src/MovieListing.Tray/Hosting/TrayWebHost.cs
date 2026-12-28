using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MovieListing.Infrastructure;
using MovieListing.WebHost;

namespace MovieListing.Tray.Hosting;

/// <summary>Runs the shared Blazor web host inside the tray process, bound to loopback only.</summary>
internal sealed class TrayWebHost : IDisposable
{
    private const string FallbackUrl = "http://127.0.0.1:5187/";

    private readonly WebApplication _app;
    private readonly TrayLog _log;
    private bool _disposed;

    private TrayWebHost(WebApplication app, TrayLog log, string url, string appDataDirectory)
    {
        _app = app;
        _log = log;
        Url = url;
        AppDataDirectory = appDataDirectory;
    }

    public string Url { get; }

    public string AppDataDirectory { get; }

    public static TrayWebHost Start(TrayLog log, string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(log);

        builder.AddMovieListingWebHost();

        var bindUri = LoopbackUrl.Normalize(builder.Configuration["Urls"]);
        var bindAddress = bindUri.GetLeftPart(UriPartial.Authority);
        builder.WebHost.UseUrls(bindAddress);

        WebApplication? app = null;
        try
        {
            app = builder.Build();
            app.UseMovieListingWebHostAsync().GetAwaiter().GetResult();

            try
            {
                app.StartAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex) when (IsListenFailure(ex))
            {
                throw new InvalidOperationException(
                    $"MovieListing could not listen at {bindUri.AbsoluteUri}. The port may already be in use by another program. Close that program or change Url in MovieListing.Tray/appsettings.json, then try again.",
                    ex);
            }

            var url = ResolveBrowserUrl(app, bindUri.AbsoluteUri);
            var appDataDirectory = app.Services.GetRequiredService<MovieListingOptions>().AppDataDirectory;
            return new TrayWebHost(app, log, url, appDataDirectory);
        }
        catch
        {
            if (app is not null)
            {
                try
                {
                    app.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch
                {
                    // Preserve the original startup failure.
                }
            }

            throw;
        }
    }

    private static bool IsListenFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is IOException or SocketException)
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveBrowserUrl(WebApplication app, string fallback)
    {
        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            ?? addresses?.FirstOrDefault()
            ?? fallback;
        return address.TrimEnd('/') + "/";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            _app.StopAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _log.Error("The web host did not stop cleanly.", ex);
        }

        try
        {
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _log.Error("The web host could not be disposed cleanly.", ex);
        }
    }
}
