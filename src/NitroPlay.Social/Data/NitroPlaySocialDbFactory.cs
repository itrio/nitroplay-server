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
}
