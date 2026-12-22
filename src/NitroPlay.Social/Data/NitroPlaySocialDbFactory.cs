using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace NitroPlay.Social.Data;

public sealed class NitroPlaySocialDbFactory : IDisposable
{
    private readonly string _connectionString;
    private readonly ILogger<NitroPlaySocialDbFactory> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public NitroPlaySocialDbFactory(
        IServerApplicationPaths applicationPaths,
        ILogger<NitroPlaySocialDbFactory> logger)
    {
        _logger = logger;
        var dataDir = Path.Combine(applicationPaths.DataPath, "data");
        if (!Directory.Exists(dataDir))
        {
            dataDir = applicationPaths.DataPath;
        }

        Directory.CreateDirectory(dataDir);
        var dbPath = Path.Combine(dataDir, "nitroplay-social.db");
        _connectionString = $"Data Source={dbPath};Cache=Shared;Mode=ReadWriteCreate;Pooling=True";
    }

    public NitroPlaySocialDbFactory(string connectionString, ILogger<NitroPlaySocialDbFactory> logger)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    public NitroPlaySocialDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<NitroPlaySocialDbContext>()
            .UseSqlite(_connectionString)
            .Options;
        return new NitroPlaySocialDbContext(options);
    }

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            await using var db = CreateDbContext();
            await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;", cancellationToken).ConfigureAwait(false);
            await ApplyIncrementalSchemaUpdatesAsync(db, cancellationToken).ConfigureAwait(false);

            var existingSettings = await db.AdminSettings.FirstOrDefaultAsync(x => x.Id == 1, cancellationToken).ConfigureAwait(false);
            if (existingSettings is null)
            {
                db.AdminSettings.Add(new SocialAdminSettingsEntity
                {
                    Id = 1,
                    PublicBaseUrl = Environment.GetEnvironmentVariable("NITROPLAY_PUBLIC_URL") ?? "https://nitroplay.c-lot.co",
                    TmdbApiKey = Environment.GetEnvironmentVariable("NITROPLAY_TMDB_API_KEY"),
                    TmdbLanguage = "pt-BR",
                    UpdatedAtUtc = DateTime.UtcNow,
                });
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            _initialized = true;
            _logger.LogInformation("NitroPlay Social SQLite database initialized successfully.");
        }
        finally
        {
            _initLock.Release();
        }
    }

    public void Dispose()
    {
        _initLock.Dispose();
    }

    private static async Task ApplyIncrementalSchemaUpdatesAsync(NitroPlaySocialDbContext db, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "device_locations" (
                "DeviceId" TEXT NOT NULL CONSTRAINT "PK_device_locations" PRIMARY KEY,
                "DefaultDeviceName" TEXT NULL,
                "CustomLocationName" TEXT NULL,
                "ClientName" TEXT NULL,
                "LastUserId" TEXT NULL,
                "UpdatedAtUtc" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_device_locations_UpdatedAtUtc" ON "device_locations" ("UpdatedAtUtc");

            CREATE TABLE IF NOT EXISTS "active_watch_rooms" (
                "UserId" TEXT NOT NULL,
                "DeviceId" TEXT NOT NULL,
                "CompanionUserIdsJson" TEXT NOT NULL,
                "DeviceName" TEXT NULL,
                "LocationLabel" TEXT NULL,
                "StartedAtUtc" TEXT NOT NULL,
                "UpdatedAtUtc" TEXT NOT NULL,
                "ExpiresAtUtc" TEXT NOT NULL,
                CONSTRAINT "PK_active_watch_rooms" PRIMARY KEY ("UserId", "DeviceId")
            );
            CREATE INDEX IF NOT EXISTS "IX_active_watch_rooms_ExpiresAtUtc" ON "active_watch_rooms" ("ExpiresAtUtc");
            """,
            cancellationToken).ConfigureAwait(false);

        var conn = db.Database.GetDbConnection();
        var shouldClose = conn.State != System.Data.ConnectionState.Open;
        if (shouldClose)
        {
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var existingCols = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info('pending_watch_prompts');";
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    existingCols.Add(reader.GetString(1));
                }
            }

            if (!existingCols.Contains("SessionId"))
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"pending_watch_prompts\" ADD COLUMN \"SessionId\" TEXT NULL;", cancellationToken).ConfigureAwait(false);
            }

            if (!existingCols.Contains("Location"))
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"pending_watch_prompts\" ADD COLUMN \"Location\" TEXT NULL;", cancellationToken).ConfigureAwait(false);
            }

            if (!existingCols.Contains("CompanionsSummary"))
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"pending_watch_prompts\" ADD COLUMN \"CompanionsSummary\" TEXT NULL;", cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (shouldClose)
            {
                await conn.CloseAsync().ConfigureAwait(false);
            }
        }
    }
}
