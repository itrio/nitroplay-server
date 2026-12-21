using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Services;

public sealed class TraktImportService
{
    private const string TraktApiBase = "https://api.trakt.tv";

    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TraktImportService> _logger;

    public TraktImportService(
        NitroPlaySocialDbFactory dbFactory,
        IHttpClientFactory httpClientFactory,
        ILogger<TraktImportService> logger)
    {
        _dbFactory = dbFactory;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<TraktImportResultDto> ImportAsync(Guid userId, TraktImportRequest request, CancellationToken ct)
    {
        var result = new TraktImportResultDto();
        var items = new List<TraktImportItemDto>(request.Items ?? new List<TraktImportItemDto>());

        if (!string.IsNullOrWhiteSpace(request.TraktUsername))
        {
            await FetchPublicTraktUserAsync(request.TraktUsername.Trim(), items, result.Warnings, ct).ConfigureAwait(false);
        }

        if (items.Count == 0)
        {
            if (result.Warnings.Count == 0)
            {
                result.Warnings.Add("Nenhum item encontrado para importar.");
            }

            return result;
        }

        await using var db = _dbFactory.CreateDbContext();
        var existingSessions = await db.WatchSessionParticipants
            .Include(p => p.Session)
            .Where(p => p.UserId == userId && p.Session != null)
            .Select(p => new { p.Session!.TmdbId, p.Session.MediaType, p.Session.WatchedAtUtc })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var existingWatchlist = await db.WatchlistItems
            .Where(w => w.UserId == userId)
            .Select(w => new { w.TmdbId, w.MediaType })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var watchlistSet = existingWatchlist.Select(x => (x.TmdbId, x.MediaType)).ToHashSet();

        foreach (var item in items)
        {
            if (item.TmdbId <= 0)
            {
                continue;
            }

            var mediaType = TmdbService.NormalizeMediaType(item.MediaType);

            // Seed cache lightweight entry if missing (avoid hammering TMDB for 1000+ imported items)
            var cached = await db.TmdbCache.FirstOrDefaultAsync(c => c.TmdbId == item.TmdbId && c.MediaType == mediaType, ct).ConfigureAwait(false);
            if (cached is null)
            {
                db.TmdbCache.Add(new TmdbCacheEntity
                {
                    TmdbId = item.TmdbId,
                    MediaType = mediaType,
                    Title = item.Title ?? $"TMDB #{item.TmdbId}",
                    ReleaseYear = item.ReleaseYear,
                    UpdatedAtUtc = DateTime.MinValue, // triggers lazy TMDB hydration when viewed
                });
            }

            if (item.AddToWatchlistOnly)
            {
                if (watchlistSet.Add((item.TmdbId, mediaType)))
                {
                    db.WatchlistItems.Add(new WatchlistItemEntity
                    {
                        UserId = userId,
                        TmdbId = item.TmdbId,
                        MediaType = mediaType,
                        AddedAtUtc = DateTime.UtcNow,
                    });
                    result.WatchlistImported++;
                }
                else
                {
                    result.SkippedDuplicates++;
                }

                continue;
            }

            var watchedAt = item.WatchedAtUtc?.ToUniversalTime() ?? DateTime.UtcNow;
            var isDup = existingSessions.Any(s =>
                s.TmdbId == item.TmdbId
                && s.MediaType == mediaType
                && Math.Abs((s.WatchedAtUtc - watchedAt).TotalHours) < 24);

            if (isDup)
            {
                result.SkippedDuplicates++;
                continue;
            }

            var normalizedRating = WatchSessionService.ClampRating(item.Rating);
            var session = new WatchSessionEntity
            {
                Id = Guid.NewGuid(),
                CreatorUserId = userId,
                TmdbId = item.TmdbId,
                MediaType = mediaType,
                WatchedAtUtc = watchedAt,
                Location = "Importado do Trakt",
                IsRewatch = false,
                IsGroupSession = false,
                CreatedAtUtc = DateTime.UtcNow,
            };
            session.Participants.Add(new WatchSessionParticipantEntity
            {
                SessionId = session.Id,
                UserId = userId,
                Status = "confirmed",
                Rating = normalizedRating,
                RatedAtUtc = normalizedRating.HasValue ? watchedAt : null,
            });
            db.WatchSessions.Add(session);
            existingSessions.Add(new { TmdbId = item.TmdbId, MediaType = mediaType, WatchedAtUtc = watchedAt });
            result.SessionsImported++;
            if (normalizedRating.HasValue)
            {
                result.RatingsImported++;
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return result;
    }

    private async Task FetchPublicTraktUserAsync(string username, List<TraktImportItemDto> output, List<string> warnings, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var settings = await db.AdminSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct).ConfigureAwait(false);
        var clientId = settings?.TraktClientId;

        if (string.IsNullOrWhiteSpace(clientId))
        {
            warnings.Add("Trakt Client ID não configurado pelo administrador. Configure em Admin → Configurações ou envie o arquivo JSON exportado do Trakt.");
            return;
        }

        var client = _httpClientFactory.CreateClient("NitroPlayTrakt");
        var encodedUser = Uri.EscapeDataString(username);

        // Fetch ratings map first so we attach ratings onto watched items
        var ratingsMap = new Dictionary<(int TmdbId, string MediaType), double>();
        try
        {
            using var ratingsDoc = await SendTraktGetAsync(client, $"/users/{encodedUser}/ratings/all", clientId, ct).ConfigureAwait(false);
            if (ratingsDoc is not null && ratingsDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in ratingsDoc.RootElement.EnumerateArray())
                {
                    var type = el.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                    var rating = el.TryGetProperty("rating", out var rt) && rt.TryGetDouble(out var d) ? d : (double?)null;
                    if (rating.HasValue && TryExtractTraktMedia(el, type, out var tid, out var mt, out _, out _))
                    {
                        ratingsMap[(tid, mt)] = rating.Value;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not fetch Trakt ratings for {Username}", username);
        }

        // Watched movies & shows
        foreach (var kind in new[] { "movies", "shows" })
        {
            try
            {
                using var doc = await SendTraktGetAsync(client, $"/users/{encodedUser}/watched/{kind}", clientId, ct).ConfigureAwait(false);
                if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    warnings.Add($"Não foi possível ler {kind} públicos do usuário Trakt '{username}'. Verifique se o perfil é público.");
                    continue;
                }

                var singular = kind == "shows" ? "show" : "movie";
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (!TryExtractTraktMedia(el, singular, out var tid, out var mt, out var title, out var year))
                    {
                        continue;
                    }

                    DateTime? watchedAt = null;
                    if (el.TryGetProperty("last_watched_at", out var lw) && lw.ValueKind == JsonValueKind.String
                        && DateTime.TryParse(lw.GetString(), out var parsedDate))
                    {
                        watchedAt = parsedDate.ToUniversalTime();
                    }

                    ratingsMap.TryGetValue((tid, mt), out var foundRating);
                    output.Add(new TraktImportItemDto
                    {
                        TmdbId = tid,
                        MediaType = mt,
                        Title = title,
                        ReleaseYear = year,
                        WatchedAtUtc = watchedAt,
                        Rating = foundRating > 0 ? foundRating : null,
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Trakt fetch failed for {Username}/{Kind}", username, kind);
                warnings.Add($"Erro ao buscar {kind} do Trakt: {ex.Message}");
            }
        }

        // Watchlist
        try
        {
            using var wlDoc = await SendTraktGetAsync(client, $"/users/{encodedUser}/watchlist", clientId, ct).ConfigureAwait(false);
            if (wlDoc is not null && wlDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in wlDoc.RootElement.EnumerateArray())
                {
                    var type = el.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                    if (TryExtractTraktMedia(el, type, out var tid, out var mt, out var title, out var year))
                    {
                        output.Add(new TraktImportItemDto
                        {
                            TmdbId = tid,
                            MediaType = mt,
                            Title = title,
                            ReleaseYear = year,
                            AddToWatchlistOnly = true,
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not fetch Trakt watchlist for {Username}", username);
        }
    }

    private static async Task<JsonDocument?> SendTraktGetAsync(HttpClient client, string path, string clientId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, TraktApiBase + path);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Add("trakt-api-version", "2");
        req.Headers.Add("trakt-api-key", clientId);
        req.Headers.UserAgent.ParseAdd("NitroPlay/12.4");

        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private static bool TryExtractTraktMedia(JsonElement parent, string? type, out int tmdbId, out string mediaType, out string? title, out int? year)
    {
        tmdbId = 0;
        mediaType = "movie";
        title = null;
        year = null;

        if (type is not ("movie" or "show"))
        {
            return false;
        }

        mediaType = type == "show" ? "tv" : "movie";
        if (!parent.TryGetProperty(type, out var node) || node.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!node.TryGetProperty("ids", out var ids) || !ids.TryGetProperty("tmdb", out var tmdbEl) || tmdbEl.ValueKind != JsonValueKind.Number || !tmdbEl.TryGetInt32(out tmdbId) || tmdbId <= 0)
        {
            return false;
        }

        title = node.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        year = node.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number && y.TryGetInt32(out var yr) ? yr : null;
        return true;
    }
}
