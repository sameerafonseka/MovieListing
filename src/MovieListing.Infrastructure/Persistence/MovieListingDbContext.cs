using Microsoft.EntityFrameworkCore;
using MovieListing.Core.Models;

namespace MovieListing.Infrastructure.Persistence;

public sealed class MovieListingDbContext(DbContextOptions<MovieListingDbContext> options) : DbContext(options)
{
    public DbSet<LibraryFolder> LibraryFolders => Set<LibraryFolder>();
    public DbSet<Movie> Movies => Set<Movie>();
    public DbSet<MovieGenre> MovieGenres => Set<MovieGenre>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LibraryFolder>(entity =>
        {
            entity.HasKey(f => f.Id);
            entity.Property(f => f.Path).HasMaxLength(1024).IsRequired();
            entity.HasIndex(f => f.Path).IsUnique();
            entity.HasMany(f => f.Movies)
                .WithOne(m => m.LibraryFolder)
                .HasForeignKey(m => m.LibraryFolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Movie>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.FolderPath).HasMaxLength(1024).IsRequired();
            entity.Property(m => m.FolderName).HasMaxLength(512).IsRequired();
            entity.Property(m => m.VideoFilePath).HasMaxLength(1024).IsRequired();
            entity.Property(m => m.VideoFileName).HasMaxLength(512).IsRequired();
            entity.Property(m => m.Title).HasMaxLength(512).IsRequired();
            entity.Property(m => m.OriginalTitle).HasMaxLength(512);
            entity.Property(m => m.ImdbId).HasMaxLength(32);
            entity.Property(m => m.RatedRaw).HasMaxLength(64);
            entity.Property(m => m.PosterFileName).HasMaxLength(256);
            entity.Property(m => m.Source).HasMaxLength(128);
            entity.Property(m => m.ErrorMessage).HasMaxLength(1024);
            entity.Property(m => m.NoticeMessage).HasMaxLength(1024);
            entity.HasIndex(m => m.FolderPath).IsUnique();
            entity.HasIndex(m => m.State);
            entity.HasIndex(m => m.ImdbRating);
            entity.HasIndex(m => m.Year);
            entity.HasIndex(m => m.ParentalRating);
            entity.HasMany(m => m.MovieGenres)
                .WithOne(g => g.Movie)
                .HasForeignKey(g => g.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MovieGenre>(entity =>
        {
            entity.HasKey(g => new { g.MovieId, g.Name });
            entity.Property(g => g.Name).HasMaxLength(64).IsRequired();
            entity.HasIndex(g => g.Name);
        });
    }
}
