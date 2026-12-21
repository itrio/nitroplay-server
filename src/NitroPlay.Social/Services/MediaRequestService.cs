using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Services;

public sealed class MediaRequestService
{
    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly TmdbService _tmdbService;
    private readonly UserLookupHelper _userLookup;
    private readonly NotificationDispatcher _notifications;
    private readonly ILogger<MediaRequestService> _logger;

    public MediaRequestService(
        NitroPlaySocialDbFactory dbFactory,
        TmdbService tmdbService,
        UserLookupHelper userLookup,
        NotificationDispatcher notifications,
        ILogger<MediaRequestService> logger)
    {
        _dbFactory = dbFactory;
        _tmdbService = tmdbService;
        _userLookup = userLookup;
        _notifications = notifications;
        _logger = logger;
    }

    public async Task<MediaRequestDto> CreateOrVoteRequestAsync(Guid userId, CreateMediaRequestDto dto, CancellationToken ct)
    {
        var mediaType = TmdbService.NormalizeMediaType(dto.MediaType);
        var cached = await _tmdbService.EnsureCachedAsync(dto.TmdbId, mediaType, ct: ct).ConfigureAwait(false);
        var localItem = _tmdbService.FindLocalItemByTmdbId(dto.TmdbId, mediaType);

        await using var db = _dbFactory.CreateDbContext();
        var existing = await db.MediaRequests
            .Include(r => r.Votes)
            .FirstOrDefaultAsync(r => r.TmdbId == dto.TmdbId && r.MediaType == mediaType && (r.Status == "pending" || r.Status == "approved"), ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            if (!existing.Votes.Any(v => v.UserId.Equals(userId)))
            {
                existing.Votes.Add(new MediaRequestVoteEntity
                {
                    RequestId = existing.Id,
                    UserId = userId,
                    CreatedAtUtc = DateTime.UtcNow,
                });
                existing.UpdatedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return await MapRequestAsync(existing, cached, userId, ct).ConfigureAwait(false);
        }

        var entity = new MediaRequestEntity
        {
            Id = Guid.NewGuid(),
            TmdbId = dto.TmdbId,
            MediaType = mediaType,
            SeasonsJson = dto.Seasons is { Count: > 0 } ? JsonSerializer.Serialize(dto.Seasons.Distinct().OrderBy(x => x).ToList()) : null,
            RequestedByUserId = userId,
            Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim(),
            Status = localItem is not null ? "available" : "pending",
            FulfilledJellyfinItemId = localItem?.Id,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        };

        entity.Votes.Add(new MediaRequestVoteEntity
        {
            RequestId = entity.Id,
            UserId = userId,
            CreatedAtUtc = DateTime.UtcNow,
        });

        db.MediaRequests.Add(entity);

        db.ActivityEvents.Add(new ActivityEventEntity
        {
            Id = Guid.NewGuid(),
            ActorUserId = userId,
            EventType = "request",
            TargetId = entity.Id,
            TmdbId = dto.TmdbId,
            MediaType = mediaType,
            PayloadJson = JsonSerializer.Serialize(new
            {
                title = cached.Title,
                note = entity.Note,
                status = entity.Status,
            }),
            CreatedAtUtc = DateTime.UtcNow,
        });

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        if (entity.Status == "pending")
        {
            var requester = _userLookup.GetSummary(userId);
            var typeLabel = mediaType == "tv" ? "a série" : "o filme";
            var yearLabel = cached.ReleaseYear.HasValue ? $" ({cached.ReleaseYear})" : string.Empty;
            var noteText = string.IsNullOrWhiteSpace(entity.Note) ? string.Empty : $" — Obs.: \"{entity.Note}\"";
            await _notifications.NotifyAdminsAsync(
                "request_new",
                $"Novo pedido: {cached.Title}{yearLabel}",
                $"{requester.Name} pediu {typeLabel} {cached.Title}{yearLabel}{noteText}.",
                "/web/index.html#!/nitroplay/requests",
                TmdbService.BuildPosterUrl(cached.PosterPath),
                entity.Id,
                ct).ConfigureAwait(false);
        }

        return await MapRequestAsync(entity, cached, userId, ct).ConfigureAwait(false);
    }

    public async Task<MediaRequestDto?> ToggleVoteAsync(Guid requestId, Guid userId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var req = await db.MediaRequests
            .Include(r => r.Votes)
            .FirstOrDefaultAsync(r => r.Id == requestId, ct)
            .ConfigureAwait(false);

        if (req is null)
        {
            return null;
        }

        var existingVote = req.Votes.FirstOrDefault(v => v.UserId.Equals(userId));
        if (existingVote is not null)
        {
            if (!req.RequestedByUserId.Equals(userId))
            {
                db.MediaRequestVotes.Remove(existingVote);
                req.Votes.Remove(existingVote);
            }
        }
        else
        {
            var vote = new MediaRequestVoteEntity
            {
                RequestId = req.Id,
                UserId = userId,
                CreatedAtUtc = DateTime.UtcNow,
            };
            db.MediaRequestVotes.Add(vote);
            req.Votes.Add(vote);
        }

        req.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var cached = await _tmdbService.EnsureCachedAsync(req.TmdbId, req.MediaType, ct: ct).ConfigureAwait(false);
        return await MapRequestAsync(req, cached, userId, ct).ConfigureAwait(false);
    }

    public async Task<MediaRequestDto?> UpdateStatusAsync(Guid requestId, Guid adminUserId, UpdateMediaRequestStatusDto dto, CancellationToken ct)
    {
        var normalizedStatus = dto.Status?.Trim().ToLowerInvariant() switch
        {
            "pending" => "pending",
            "approved" => "approved",
            "available" => "available",
            "declined" => "declined",
            _ => "pending",
        };

        await using var db = _dbFactory.CreateDbContext();
        var req = await db.MediaRequests
            .Include(r => r.Votes)
            .FirstOrDefaultAsync(r => r.Id == requestId, ct)
            .ConfigureAwait(false);

        if (req is null)
        {
            return null;
        }

        var previousStatus = req.Status;
        req.Status = normalizedStatus;
        if (dto.AdminNote is not null)
        {
            req.AdminNote = string.IsNullOrWhiteSpace(dto.AdminNote) ? null : dto.AdminNote.Trim();
        }

        if (dto.FulfilledJellyfinItemId.HasValue)
        {
            req.FulfilledJellyfinItemId = dto.FulfilledJellyfinItemId;
        }
        else if (normalizedStatus == "available")
        {
            var localItem = _tmdbService.FindLocalItemByTmdbId(req.TmdbId, req.MediaType);
            if (localItem is not null)
            {
                req.FulfilledJellyfinItemId = localItem.Id;
            }
        }

        req.UpdatedAtUtc = DateTime.UtcNow;

        var cached = await _tmdbService.EnsureCachedAsync(req.TmdbId, req.MediaType, ct: ct).ConfigureAwait(false);

        if (normalizedStatus == "available" && previousStatus != "available")
        {
            db.ActivityEvents.Add(new ActivityEventEntity
            {
                Id = Guid.NewGuid(),
                ActorUserId = adminUserId,
                EventType = "request_available",
                TargetId = req.Id,
                TmdbId = req.TmdbId,
                MediaType = req.MediaType,
                PayloadJson = JsonSerializer.Serialize(new { title = cached.Title }),
                CreatedAtUtc = DateTime.UtcNow,
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        if (normalizedStatus != previousStatus)
        {
            await NotifyParticipantsOfStatusChangeAsync(req, cached, ct).ConfigureAwait(false);
        }

        return await MapRequestAsync(req, cached, adminUserId, ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteRequestAsync(Guid requestId, Guid userId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var req = await db.MediaRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct).ConfigureAwait(false);
        if (req is null)
        {
            return false;
        }

        if (!req.RequestedByUserId.Equals(userId) && !_userLookup.IsAdmin(userId))
        {
            return false;
        }

        var events = await db.ActivityEvents.Where(e => e.TargetId == requestId).ToListAsync(ct).ConfigureAwait(false);
        db.ActivityEvents.RemoveRange(events);
        db.MediaRequests.Remove(req);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<List<MediaRequestDto>> ListRequestsAsync(Guid currentUserId, string? statusFilter, int skip, int limit, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var query = db.MediaRequests.Include(r => r.Votes).AsQueryable();

        if (!string.IsNullOrWhiteSpace(statusFilter) && !string.Equals(statusFilter, "all", StringComparison.OrdinalIgnoreCase))
        {
            var s = statusFilter.Trim().ToLowerInvariant();
            query = query.Where(r => r.Status == s);
        }

        var rows = await query
            .OrderByDescending(r => r.Votes.Count)
            .ThenByDescending(r => r.CreatedAtUtc)
            .Skip(Math.Max(0, skip))
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return await MapRequestListAsync(rows, currentUserId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Automatically marks pending/approved requests as "available" when the requested movie/series lands in Jellyfin.
    /// </summary>
    public async Task TryAutoFulfillByTmdbAsync(int tmdbId, string mediaType, Guid jellyfinItemId, CancellationToken ct)
    {
        var normType = TmdbService.NormalizeMediaType(mediaType);
        await using var db = _dbFactory.CreateDbContext();
        var matching = await db.MediaRequests
            .Include(r => r.Votes)
            .Where(r => r.TmdbId == tmdbId && r.MediaType == normType && (r.Status == "pending" || r.Status == "approved"))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (matching.Count == 0)
        {
            return;
        }

        var cached = await _tmdbService.EnsureCachedAsync(tmdbId, normType, ct: ct).ConfigureAwait(false);

        foreach (var req in matching)
        {
            req.Status = "available";
            req.FulfilledJellyfinItemId = jellyfinItemId;
            req.UpdatedAtUtc = DateTime.UtcNow;

            db.ActivityEvents.Add(new ActivityEventEntity
            {
                Id = Guid.NewGuid(),
                ActorUserId = req.RequestedByUserId,
                EventType = "request_available",
                TargetId = req.Id,
                TmdbId = tmdbId,
                MediaType = normType,
                PayloadJson = JsonSerializer.Serialize(new { title = cached.Title, autoFulfilled = true }),
                CreatedAtUtc = DateTime.UtcNow,
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        foreach (var req in matching)
        {
            _logger.LogInformation("Auto-fulfilled NitroPlay media request {RequestId} for {MediaType}/{TmdbId}", req.Id, normType, tmdbId);
            await NotifyParticipantsOfStatusChangeAsync(req, cached, ct).ConfigureAwait(false);
        }
    }

    public async Task<List<MediaRequestDto>> MapRequestListAsync(List<MediaRequestEntity> requests, Guid currentUserId, CancellationToken ct)
    {
        if (requests.Count == 0)
        {
            return new List<MediaRequestDto>();
        }

        var tmdbIds = requests.Select(r => r.TmdbId).Distinct().ToList();
        await using var db = _dbFactory.CreateDbContext();
        var caches = await db.TmdbCache.AsNoTracking().Where(c => tmdbIds.Contains(c.TmdbId)).ToListAsync(ct).ConfigureAwait(false);
        var cacheMap = caches.ToDictionary(c => (c.TmdbId, c.MediaType));

        var summaries = requests
            .Select(r => (r.TmdbId, r.MediaType))
            .Distinct()
            .Select(k => cacheMap.TryGetValue(k, out var c)
                ? TmdbService.ToSummary(c)
                : new MediaSummaryDto { TmdbId = k.TmdbId, MediaType = k.MediaType, Title = $"Título #{k.TmdbId}" })
            .ToList();

        var enriched = await _tmdbService.EnrichSummariesAsync(summaries, currentUserId, ct).ConfigureAwait(false);
        var enrichedMap = enriched.ToDictionary(m => (m.TmdbId, m.MediaType));

        return requests.Select(req =>
        {
            enrichedMap.TryGetValue((req.TmdbId, req.MediaType), out var media);
            return BuildDto(req, media ?? new MediaSummaryDto { TmdbId = req.TmdbId, MediaType = req.MediaType }, currentUserId);
        }).ToList();
    }

    private async Task<MediaRequestDto> MapRequestAsync(MediaRequestEntity req, TmdbCacheEntity cached, Guid currentUserId, CancellationToken ct)
    {
        var summary = (await _tmdbService.EnrichSummariesAsync(new List<MediaSummaryDto> { TmdbService.ToSummary(cached) }, currentUserId, ct).ConfigureAwait(false)).First();
        return BuildDto(req, summary, currentUserId);
    }

    private MediaRequestDto BuildDto(MediaRequestEntity req, MediaSummaryDto media, Guid currentUserId)
    {
        List<int>? seasons = null;
        if (!string.IsNullOrWhiteSpace(req.SeasonsJson))
        {
            try
            {
                seasons = JsonSerializer.Deserialize<List<int>>(req.SeasonsJson);
            }
            catch
            {
                // ignore malformed json
            }
        }

        return new MediaRequestDto
        {
            Id = req.Id,
            Media = media,
            Seasons = seasons,
            RequestedBy = _userLookup.GetSummary(req.RequestedByUserId),
            Note = req.Note,
            Status = req.Status,
            AdminNote = req.AdminNote,
            FulfilledJellyfinItemId = req.FulfilledJellyfinItemId ?? media.JellyfinItemId,
            VoteCount = req.Votes.Count,
            HasMyVote = req.Votes.Any(v => v.UserId.Equals(currentUserId)),
            Voters = req.Votes.Select(v => _userLookup.GetSummary(v.UserId)).ToList(),
            CreatedAtUtc = req.CreatedAtUtc,
            UpdatedAtUtc = req.UpdatedAtUtc,
        };
    }

    private async Task NotifyParticipantsOfStatusChangeAsync(MediaRequestEntity req, TmdbCacheEntity cached, CancellationToken ct)
    {
        var userIds = req.Votes.Select(v => v.UserId).Append(req.RequestedByUserId).Distinct().ToList();
        var posterUrl = TmdbService.BuildPosterUrl(cached.PosterPath);

        string title;
        string body;
        string actionPath;

        switch (req.Status)
        {
            case "available":
                title = $"Já disponível: {cached.Title}!";
                body = $"{cached.Title} que você pediu já chegou na NitroPlay! É só dar o play.";
                actionPath = req.FulfilledJellyfinItemId.HasValue
                    ? $"/web/index.html#!/details?id={req.FulfilledJellyfinItemId.Value:N}"
                    : $"/web/index.html#!/nitroplay/title/{req.MediaType}/{req.TmdbId}";
                break;

            case "approved":
                title = $"Pedido aprovado: {cached.Title}";
                body = $"Seu pedido de {cached.Title} foi aprovado e está sendo providenciado!";
                actionPath = "/web/index.html#!/nitroplay/requests";
                break;

            case "declined":
                var reason = string.IsNullOrWhiteSpace(req.AdminNote) ? string.Empty : $" Motivo: {req.AdminNote}";
                title = $"Pedido recusado: {cached.Title}";
                body = $"O pedido de {cached.Title} não pôde ser atendido.{reason}";
                actionPath = "/web/index.html#!/nitroplay/requests";
                break;

            default:
                return;
        }

        foreach (var uid in userIds)
        {
            await _notifications.NotifyUserAsync(
                uid,
                req.Status == "available" ? "request_available" : "request_update",
                title,
                body,
                actionPath,
                posterUrl,
                req.Id,
                ct).ConfigureAwait(false);
        }
    }
}
