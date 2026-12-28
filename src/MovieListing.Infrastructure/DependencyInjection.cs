using System.Data;
using System.Data.Common;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieListing.Core.Services;
using MovieListing.Infrastructure.Persistence;
using MovieListing.Infrastructure.Services;

namespace MovieListing.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers the host-agnostic services shared by the Blazor Server and future Hybrid apps.</summary>
    public static IServiceCollection AddMovieListing(this IServiceCollection services, Action<MovieListingOptions> configure)
    {
        var options = new MovieListingOptions();
        configure(options);
        options.AppDataDirectory = Path.GetFullPath(options.AppDataDirectory);
        Directory.CreateDirectory(options.AppDataDirectory);

        services.AddSingleton(options);
        services.AddSingleton(new PathMapper(options));
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IMovieFileStore, Storage.MovieFileStore>();
        services.AddSingleton<ILibraryJobService, LibraryJobService>();
        services.AddSingleton<ILibraryChangeNotifier, LibraryChangeNotifier>();

        var connectionString = $"Data Source={Path.Combine(options.AppDataDirectory, "catalog.db")};Default Timeout=10";
        services.AddDbContextFactory<MovieListingDbContext>(builder => builder
            .UseSqlite(connectionString)
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, Persistence.PathMappingModelCacheKeyFactory>());

        services.AddScoped<ILibraryService, LibraryService>();
        services.AddScoped<ILibraryFolderService, LibraryFolderService>();
        services.AddScoped<IMovieCatalogService, MovieCatalogService>();
        services.AddScoped<IPlaylistService, PlaylistService>();
        services.AddScoped<IMovieMetadataService, MovieMetadataService>();
        services.AddScoped<IFileSystemService, FileSystemService>();
        services.AddScoped<LibraryScanner>();

        services.AddHttpClient<IOmdbClient, OmdbClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(25);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieListing/1.0 (local movie library)");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        });

        services.AddHttpClient<PosterDownloader>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieListing/1.0 (local movie library)");
        });

        services.AddHttpClient<IFilmsLkPosterFinder, FilmsLkPosterFinder>(ConfigureFilmsLkClient);
        services.AddHttpClient<IFilmsLkClient, FilmsLkPosterFinder>(ConfigureFilmsLkClient);

        services.AddHttpClient<ITmdbClient, TmdbClient>(client =>
        {
            client.BaseAddress = new Uri("https://api.themoviedb.org/3/");
            client.Timeout = TimeSpan.FromSeconds(25);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieListing/1.0 (local movie library)");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        });

        services.AddHttpClient<IImdbParentsGuideClient, ImdbParentsGuideClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        });

        services.AddHttpClient<IImdbTitleFactsClient, ImdbTitleFactsClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        });

        services.AddHttpClient<IImdbTitleClient, ImdbTitleClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        });

        return services;
    }

    private static void ConfigureFilmsLkClient(HttpClient client)
    {
        client.BaseAddress = new Uri("https://www.films.lk/");
        client.Timeout = TimeSpan.FromSeconds(20);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieListing/1.0 (local movie library)");
    }

    /// <summary>Creates the local catalog on first launch. Safe to call on every start.</summary>
    public static async Task InitializeMovieListingAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieListingDbContext>>();
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Database.EnsureCreatedAsync(ct).ConfigureAwait(false);
        await EnsureAddedColumnsAsync(db, ct).ConfigureAwait(false);
        await EnsureLibrarySchemaAsync(db, ct).ConfigureAwait(false);
        await EnsurePlaylistSchemaAsync(db, ct).ConfigureAwait(false);
        await EnsurePeopleSchemaAsync(db, ct).ConfigureAwait(false);
        await CreditStore.BackfillAsync(db, ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);

        // Reading the saved keys re-encrypts legacy Windows DPAPI entries with the portable key file so
        // other hosts sharing this app data folder (such as the Docker container) can read them too.
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.GetOmdbApiKeyAsync(ct).ConfigureAwait(false);
        await settings.GetTmdbCredentialAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// EnsureCreated does not alter an existing catalog.db, so add columns introduced after the
    /// database was first created. SQLite only supports ADD COLUMN, which is all this needs.
    /// </summary>
    private static async Task EnsureAddedColumnsAsync(MovieListingDbContext db, CancellationToken ct)
    {
        (string Table, string Column, string Definition)[] additions =
        [
            ("Movies", "SexNuditySeverity", "INTEGER NOT NULL DEFAULT 0"),
            ("Movies", "ViolenceSeverity", "INTEGER NOT NULL DEFAULT 0"),
            ("Movies", "ParentsGuideFetchedUtc", "TEXT NULL"),
            ("Movies", "SourceId", "TEXT NULL"),
            ("Movies", "TmdbId", "TEXT NULL"),
            ("Movies", "TrailerUrl", "TEXT NULL")
        ];

        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        try
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA table_info(\"Movies\");";
                await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    existing.Add(reader.GetString(1));
                }
            }

            foreach (var (tableName, columnName, columnDefinition) in additions)
            {
                if (existing.Contains(columnName))
                {
                    continue;
                }

                await using var alter = connection.CreateCommand();
                alter.CommandText = $"ALTER TABLE \"{tableName}\" ADD COLUMN \"{columnName}\" {columnDefinition};";
                await alter.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Upgrades a catalog created before multiple libraries existed: adds the Libraries table,
    /// attaches every existing folder to a default "Movies" library, and replaces the old
    /// global folder indexes with per-library composite unique indexes.
    /// </summary>
    private static async Task EnsureLibrarySchemaAsync(MovieListingDbContext db, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await ExecuteAsync(connection, """
                CREATE TABLE IF NOT EXISTS "Libraries" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_Libraries" PRIMARY KEY,
                    "Name" TEXT NOT NULL,
                    "CreatedUtc" TEXT NOT NULL
                );
                """, ct).ConfigureAwait(false);
            await ExecuteAsync(connection,
                "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Libraries_Name\" ON \"Libraries\" (\"Name\");",
                ct).ConfigureAwait(false);

            var folderColumns = await ReadColumnsAsync(connection, "LibraryFolders", ct).ConfigureAwait(false);
            if (!folderColumns.Contains("LibraryId"))
            {
                await ExecuteAsync(connection,
                    "ALTER TABLE \"LibraryFolders\" ADD COLUMN \"LibraryId\" TEXT NULL;",
                    ct).ConfigureAwait(false);
            }

            var orphanCount = await ExecuteScalarLongAsync(
                connection,
                "SELECT COUNT(*) FROM \"LibraryFolders\" WHERE \"LibraryId\" IS NULL OR \"LibraryId\" = '';",
                ct).ConfigureAwait(false);

            if (orphanCount > 0)
            {
                var defaultLibraryId = await ExecuteScalarStringAsync(
                    connection,
                    "SELECT \"Id\" FROM \"Libraries\" ORDER BY \"CreatedUtc\" LIMIT 1;",
                    ct).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(defaultLibraryId))
                {
                    // EF Core stores Guid values as uppercase TEXT in SQLite; match that format.
                    defaultLibraryId = Guid.NewGuid().ToString().ToUpperInvariant();
                    await using var insert = connection.CreateCommand();
                    insert.CommandText = "INSERT INTO \"Libraries\" (\"Id\", \"Name\", \"CreatedUtc\") VALUES ($id, $name, $created);";
                    var idParameter = insert.CreateParameter();
                    idParameter.ParameterName = "$id";
                    idParameter.Value = defaultLibraryId;
                    insert.Parameters.Add(idParameter);
                    var nameParameter = insert.CreateParameter();
                    nameParameter.ParameterName = "$name";
                    nameParameter.Value = "Movies";
                    insert.Parameters.Add(nameParameter);
                    var createdParameter = insert.CreateParameter();
                    createdParameter.ParameterName = "$created";
                    createdParameter.Value = DateTime.UtcNow.ToString("O");
                    insert.Parameters.Add(createdParameter);
                    await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using var update = connection.CreateCommand();
                update.CommandText = "UPDATE \"LibraryFolders\" SET \"LibraryId\" = $id WHERE \"LibraryId\" IS NULL OR \"LibraryId\" = '';";
                var updateParameter = update.CreateParameter();
                updateParameter.ParameterName = "$id";
                updateParameter.Value = defaultLibraryId;
                update.Parameters.Add(updateParameter);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await ExecuteAsync(connection, "DROP INDEX IF EXISTS \"IX_LibraryFolders_Path\";", ct).ConfigureAwait(false);
            await ExecuteAsync(connection,
                "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_LibraryFolders_LibraryId_Path\" ON \"LibraryFolders\" (\"LibraryId\", \"Path\");",
                ct).ConfigureAwait(false);

            await ExecuteAsync(connection, "DROP INDEX IF EXISTS \"IX_Movies_FolderPath\";", ct).ConfigureAwait(false);
            await ExecuteAsync(connection,
                "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Movies_LibraryFolderId_FolderPath\" ON \"Movies\" (\"LibraryFolderId\", \"FolderPath\");",
                ct).ConfigureAwait(false);
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task EnsurePlaylistSchemaAsync(MovieListingDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Playlists" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Playlists" PRIMARY KEY,
                "Name" TEXT NOT NULL,
                "CreatedUtc" TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Playlists_Name" ON "Playlists" ("Name");
            CREATE TABLE IF NOT EXISTS "PlaylistItems" (
                "PlaylistId" TEXT NOT NULL,
                "FolderPath" TEXT NOT NULL,
                CONSTRAINT "PK_PlaylistItems" PRIMARY KEY ("PlaylistId", "FolderPath"),
                CONSTRAINT "FK_PlaylistItems_Playlists_PlaylistId" FOREIGN KEY ("PlaylistId") REFERENCES "Playlists" ("Id") ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS "IX_PlaylistItems_FolderPath" ON "PlaylistItems" ("FolderPath");
            """, ct).ConfigureAwait(false);
    }

    private static async Task EnsurePeopleSchemaAsync(MovieListingDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "People" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_People" PRIMARY KEY,
                "Name" TEXT NOT NULL,
                "NormalizedName" TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_People_NormalizedName" ON "People" ("NormalizedName");
            CREATE TABLE IF NOT EXISTS "MovieCredits" (
                "MovieId" TEXT NOT NULL,
                "PersonId" TEXT NOT NULL,
                "Role" INTEGER NOT NULL,
                "Character" TEXT NULL,
                "Order" INTEGER NULL,
                "Job" TEXT NULL,
                CONSTRAINT "PK_MovieCredits" PRIMARY KEY ("MovieId", "PersonId", "Role"),
                CONSTRAINT "FK_MovieCredits_Movies_MovieId" FOREIGN KEY ("MovieId") REFERENCES "Movies" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_MovieCredits_People_PersonId" FOREIGN KEY ("PersonId") REFERENCES "People" ("Id") ON DELETE RESTRICT
            );
            CREATE INDEX IF NOT EXISTS "IX_MovieCredits_PersonId_Role" ON "MovieCredits" ("PersonId", "Role");
            """, ct).ConfigureAwait(false);
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<HashSet<string>> ReadColumnsAsync(DbConnection connection, string table, CancellationToken ct)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static async Task<long> ExecuteScalarLongAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? 0 : Convert.ToInt64(value);
    }

    private static async Task<string?> ExecuteScalarStringAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToString(value);
    }
}
