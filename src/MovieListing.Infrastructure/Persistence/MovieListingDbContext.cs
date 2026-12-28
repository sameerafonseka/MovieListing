using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MovieListing.Core.Models;

namespace MovieListing.Infrastructure.Persistence;

public sealed class MovieListingDbContext(
    DbContextOptions<MovieListingDbContext> options,
    PathMapper pathMapper) : DbContext(options)
{
    public DbSet<Library> Libraries => Set<Library>();
    public DbSet<LibraryFolder> LibraryFolders => Set<LibraryFolder>();
    public DbSet<Movie> Movies => Set<Movie>();
    public DbSet<MovieGenre> MovieGenres => Set<MovieGenre>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<MovieCredit> MovieCredits => Set<MovieCredit>();
    public DbSet<Playlist> Playlists => Set<Playlist>();
    public DbSet<PlaylistItem> PlaylistItems => Set<PlaylistItem>();

    internal string PathMappingKey => pathMapper.CacheKey;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The catalog stores canonical folder paths so one catalog.db can be shared by hosts that mount the
        // film folders at different locations (for example D:\Films on Windows and /films in a container).
        var pathConverter = new ValueConverter<string, string>(
            local => pathMapper.ToCanonical(local),
            stored => pathMapper.ToPhysical(stored));

        modelBuilder.Entity<Library>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Name).HasMaxLength(100).IsRequired();
            entity.HasIndex(l => l.Name).IsUnique();
            entity.HasMany(l => l.Folders)
                .WithOne(f => f.Library)
                .HasForeignKey(f => f.LibraryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LibraryFolder>(entity =>
        {
            entity.HasKey(f => f.Id);
            entity.Property(f => f.Path).HasMaxLength(1024).IsRequired().HasConversion(pathConverter);
            entity.HasIndex(f => new { f.LibraryId, f.Path }).IsUnique();
            entity.HasMany(f => f.Movies)
                .WithOne(m => m.LibraryFolder)
                .HasForeignKey(m => m.LibraryFolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Movie>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.FolderPath).HasMaxLength(1024).IsRequired().HasConversion(pathConverter);
            entity.Property(m => m.FolderName).HasMaxLength(512).IsRequired();
            entity.Property(m => m.VideoFilePath).HasMaxLength(1024).IsRequired().HasConversion(pathConverter);
            entity.Property(m => m.VideoFileName).HasMaxLength(512).IsRequired();
            entity.Property(m => m.Title).HasMaxLength(512).IsRequired();
            entity.Property(m => m.OriginalTitle).HasMaxLength(512);
            entity.Property(m => m.ImdbId).HasMaxLength(32);
            entity.Property(m => m.TmdbId).HasMaxLength(32);
            entity.Property(m => m.TrailerUrl).HasMaxLength(512);
            entity.Property(m => m.RatedRaw).HasMaxLength(64);
            entity.Property(m => m.PosterFileName).HasMaxLength(256);
            entity.Property(m => m.Source).HasMaxLength(128);
            entity.Property(m => m.SourceId).HasMaxLength(512);
            entity.Property(m => m.ErrorMessage).HasMaxLength(1024);
            entity.Property(m => m.NoticeMessage).HasMaxLength(1024);
            entity.HasIndex(m => new { m.LibraryFolderId, m.FolderPath }).IsUnique();
            entity.HasIndex(m => m.State);
            entity.HasIndex(m => m.ImdbRating);
            entity.HasIndex(m => m.Year);
            entity.HasIndex(m => m.ParentalRating);
            entity.HasMany(m => m.MovieGenres)
                .WithOne(g => g.Movie)
                .HasForeignKey(g => g.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(m => m.MovieCredits)
                .WithOne(c => c.Movie)
                .HasForeignKey(c => c.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Person>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).HasMaxLength(256).IsRequired();
            entity.Property(p => p.NormalizedName).HasMaxLength(256).IsRequired();
            entity.HasIndex(p => p.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<MovieCredit>(entity =>
        {
            entity.HasKey(c => new { c.MovieId, c.PersonId, c.Role });
            entity.Property(c => c.Character).HasMaxLength(512);
            entity.Property(c => c.Job).HasMaxLength(256);
            entity.HasIndex(c => new { c.PersonId, c.Role });
            entity.HasOne(c => c.Person)
                .WithMany(p => p.Credits)
                .HasForeignKey(c => c.PersonId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MovieGenre>(entity =>
        {
            entity.HasKey(g => new { g.MovieId, g.Name });
            entity.Property(g => g.Name).HasMaxLength(64).IsRequired();
            entity.HasIndex(g => g.Name);
        });

        modelBuilder.Entity<Playlist>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).HasMaxLength(100).IsRequired();
            entity.HasIndex(p => p.Name).IsUnique();
            entity.HasMany(p => p.Items)
                .WithOne(i => i.Playlist)
                .HasForeignKey(i => i.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlaylistItem>(entity =>
        {
            entity.HasKey(i => new { i.PlaylistId, i.FolderPath });
            entity.Property(i => i.FolderPath).HasMaxLength(1024).IsRequired().HasConversion(pathConverter);
            entity.HasIndex(i => i.FolderPath);
        });
    }
}
