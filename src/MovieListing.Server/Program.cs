using MovieListing.WebHost;

var builder = WebApplication.CreateBuilder(args);
builder.AddMovieListingWebHost();

var app = builder.Build();
await app.UseMovieListingWebHostAsync();

app.Run();
