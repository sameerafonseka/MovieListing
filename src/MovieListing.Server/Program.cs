using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;
using MovieListing.Core.Services;
using MovieListing.Infrastructure;
using MovieListing.Server;
using MovieListing.Server.Components;
using MovieListing.UI.Components;
using MovieListing.UI.Services;

var builder = WebApplication.CreateBuilder(args);

// This is a single-user, local-only app: Kestrel listens on loopback (http://127.0.0.1:5187 by default).
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddMovieListing(options =>
{
    builder.Configuration.GetSection("MovieListing").Bind(options);
});
builder.Services.AddScoped<LibraryViewState>();
builder.Services.AddSingleton<IPosterUrlProvider, ServerPosterUrlProvider>();

var app = builder.Build();

await app.Services.InitializeMovieListingAsync();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseAntiforgery();
app.MapStaticAssets();

// Posters are streamed from the film folder through a narrow endpoint; raw folder paths are never exposed as static files.
app.MapGet("/posters/{id:guid}", async (Guid id, HttpContext context, IMovieCatalogService catalog) =>
{
    var movie = await catalog.GetMovieAsync(id, context.RequestAborted);
    if (movie is null || string.IsNullOrWhiteSpace(movie.PosterFileName))
    {
        return Results.NotFound();
    }

    var folder = Path.GetFullPath(movie.FolderPath);
    var posterPath = Path.GetFullPath(Path.Combine(folder, movie.PosterFileName));
    var folderPrefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;

    if (!posterPath.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(posterPath))
    {
        return Results.NotFound();
    }

    var contentType = posterPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
    context.Response.Headers.CacheControl = "private, max-age=300";
    return Results.File(posterPath, contentType);
}).WithName("MoviePoster");

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Routes).Assembly);

app.Run();
