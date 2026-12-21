using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Services;

public sealed class SocialFeedService
{
    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly TmdbService _tmdbService;
    private readonly WatchSessionService _sessionService;
    private readonly MediaRequestService _requestService;
    private readonly UserLookupHelper _userLookup;
    private readonly NotificationDispatcher _notifications;

    public SocialFeedService(
        NitroPlaySocialDbFactory dbFactory,
        TmdbService tmdbService,
        WatchSessionService sessionService,
        MediaRequestService requestService,
        UserLookupHelper userLookup,
        NotificationDispatcher notifications)
    {
        _dbFactory = dbFactory;
        _tmdbService = tmdbService;
        _sessionService = sessionService;
        _requestService = requestService;
        _userLookup = userLookup;
        _notifications = notifications;
    }

    public async Task<List<ActivityFeedItemDto>> GetFeedAsync(Guid currentUserId, Guid? filterUserId, string? filterType, int skip, int limit, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var query = db.ActivityEvents
            .Include(e => e.Reactions)
            .Include(e => e.Comments)
            .AsQueryable();

        if (filterUserId.HasValue)
        {
            var uid = filterUserId.Value;
            query = query.Where(e => e.ActorUserId == uid);
        }

        if (!string.IsNullOrWhiteSpace(filterType) && !string.Equals(filterType, "all", StringComparison.OrdinalIgnoreCase))
        {
            var t = filterType.Trim().ToLowerInvariant();
            query = query.Where(e => e.EventType == t);
        }

        var events = await query
            .OrderByDescending(e => e.CreatedAtUtc)
            .Skip(Math.Max(0, skip))
            .Take(Math.Clamp(limit, 1, 60))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (events.Count == 0)
        {
            return new List<ActivityFeedItemDto>();
        }

        var sessionIds = events
            .Where(e => e.EventType is "watch_session" or "rating")
            .Select(e => e.TargetId)
            .Distinct()
            .ToList();

        var requestIds = events
            .Where(e => e.EventType is "request" or "request_available")
            .Select(e => e.TargetId)
            .Distinct()
            .ToList();

        var sessionEntities = sessionIds.Count > 0
            ? await db.WatchSessions.Include(s => s.Participants).Where(s => sessionIds.Contains(s.Id)).ToListAsync(ct).ConfigureAwait(false)
            : new List<WatchSessionEntity>();

        var requestEntities = requestIds.Count > 0
            ? await db.MediaRequests.Include(r => r.Votes).Where(r => requestIds.Contains(r.Id)).ToListAsync(ct).ConfigureAwait(false)
            : new List<MediaRequestEntity>();

        var sessionDtos = (await _sessionService.MapSessionListAsync(sessionEntities, currentUserId, ct).ConfigureAwait(false))
            .ToDictionary(s => s.Id);
        var requestDtos = (await _requestService.MapRequestListAsync(requestEntities, currentUserId, ct).ConfigureAwait(false))
            .ToDictionary(r => r.Id);

        var items = new List<ActivityFeedItemDto>();
        foreach (var ev in events)
        {
            sessionDtos.TryGetValue(ev.TargetId, out var sessionDto);
            requestDtos.TryGetValue(ev.TargetId, out var requestDto);

            var reactionCounts = ev.Reactions
                .GroupBy(r => r.Emoji)
                .ToDictionary(g => g.Key, g => g.Count());
            var myReaction = ev.Reactions.FirstOrDefault(r => r.UserId.Equals(currentUserId))?.Emoji;

            items.Add(new ActivityFeedItemDto
            {
                Id = ev.Id,
                Actor = _userLookup.GetSummary(ev.ActorUserId),
                EventType = ev.EventType,
                TargetId = ev.TargetId,
                Media = sessionDto?.Media ?? requestDto?.Media,
                Session = sessionDto,
                Request = requestDto,
                ReactionCounts = reactionCounts,
                MyReaction = myReaction,
                Comments = ev.Comments
                    .OrderBy(c => c.CreatedAtUtc)
                    .Select(c => new ActivityCommentDto
                    {
                        Id = c.Id,
                        User = _userLookup.GetSummary(c.UserId),
                        Body = c.Body,
                        HasSpoiler = c.HasSpoiler,
                        CreatedAtUtc = c.CreatedAtUtc,
                    }).ToList(),
                CreatedAtUtc = ev.CreatedAtUtc,
            });
        }

        return items;
    }

    public async Task<Dictionary<string, int>> ToggleReactionAsync(Guid eventId, Guid userId, string emoji, CancellationToken ct)
    {
        var cleanEmoji = string.IsNullOrWhiteSpace(emoji) ? "❤️" : emoji.Trim();
        await using var db = _dbFactory.CreateDbContext();
        var ev = await db.ActivityEvents.Include(e => e.Reactions).FirstOrDefaultAsync(e => e.Id == eventId, ct).ConfigureAwait(false);
        if (ev is null)
        {
            return new Dictionary<string, int>();
        }

        var existing = ev.Reactions.FirstOrDefault(r => r.UserId.Equals(userId));
        var notify = false;
        if (existing is not null)
        {
            if (string.Equals(existing.Emoji, cleanEmoji, StringComparison.Ordinal))
            {
                db.ActivityReactions.Remove(existing);
                ev.Reactions.Remove(existing);
            }
            else
            {
                existing.Emoji = cleanEmoji;
                existing.CreatedAtUtc = DateTime.UtcNow;
                notify = true;
            }
        }
        else
        {
            var r = new ActivityReactionEntity
            {
                EventId = eventId,
                UserId = userId,
                Emoji = cleanEmoji,
                CreatedAtUtc = DateTime.UtcNow,
            };
            db.ActivityReactions.Add(r);
            ev.Reactions.Add(r);
            notify = true;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        if (notify && !ev.ActorUserId.Equals(userId))
        {
            var actor = _userLookup.GetSummary(userId);
            await _notifications.NotifyUserAsync(
                ev.ActorUserId,
                "reaction",
                $"{actor.Name} reagiu {cleanEmoji}",
                $"{actor.Name} reagiu com {cleanEmoji} à sua atividade na NitroPlay.",
                "/web/index.html#!/nitroplay/feed",
                null,
                ev.Id,
                ct).ConfigureAwait(false);
        }

        return ev.Reactions.GroupBy(r => r.Emoji).ToDictionary(g => g.Key, g => g.Count());
    }

    public async Task<ActivityCommentDto?> AddCommentAsync(Guid eventId, Guid userId, AddCommentRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Body))
        {
            return null;
        }

        await using var db = _dbFactory.CreateDbContext();
        var ev = await db.ActivityEvents.FirstOrDefaultAsync(e => e.Id == eventId, ct).ConfigureAwait(false);
        if (ev is null)
        {
            return null;
        }

        var comment = new ActivityCommentEntity
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            UserId = userId,
            Body = req.Body.Trim(),
            HasSpoiler = req.HasSpoiler,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.ActivityComments.Add(comment);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        if (!ev.ActorUserId.Equals(userId))
        {
            var author = _userLookup.GetSummary(userId);
            var preview = req.HasSpoiler ? "[Comentário com spoiler]" : comment.Body;
            await _notifications.NotifyUserAsync(
                ev.ActorUserId,
                "comment",
                $"Novo comentário de {author.Name}",
                $"{author.Name}: \"{preview}\"",
                "/web/index.html#!/nitroplay/feed",
                null,
                ev.Id,
                ct).ConfigureAwait(false);
        }

        return new ActivityCommentDto
        {
            Id = comment.Id,
            User = _userLookup.GetSummary(userId),
            Body = comment.Body,
            HasSpoiler = comment.HasSpoiler,
            CreatedAtUtc = comment.CreatedAtUtc,
        };
    }

    public async Task<bool> DeleteCommentAsync(Guid commentId, Guid userId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var comment = await db.ActivityComments.FirstOrDefaultAsync(c => c.Id == commentId, ct).ConfigureAwait(false);
        if (comment is null)
        {
            return false;
        }

        if (!comment.UserId.Equals(userId) && !_userLookup.IsAdmin(userId))
        {
            return false;
        }

        db.ActivityComments.Remove(comment);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> ToggleWatchlistAsync(Guid userId, int tmdbId, string mediaType, CancellationToken ct)
    {
        var normType = TmdbService.NormalizeMediaType(mediaType);
        await _tmdbService.EnsureCachedAsync(tmdbId, normType, ct: ct).ConfigureAwait(false);

        await using var db = _dbFactory.CreateDbContext();
        var existing = await db.WatchlistItems
            .FirstOrDefaultAsync(w => w.UserId == userId && w.TmdbId == tmdbId && w.MediaType == normType, ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            db.WatchlistItems.Remove(existing);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return false;
        }

        db.WatchlistItems.Add(new WatchlistItemEntity
        {
            UserId = userId,
            TmdbId = tmdbId,
            MediaType = normType,
            AddedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<List<MediaSummaryDto>> GetWatchlistAsync(Guid targetUserId, Guid viewerUserId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var rows = await db.WatchlistItems
            .AsNoTracking()
            .Where(w => w.UserId == targetUserId)
            .OrderByDescending(w => w.AddedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return new List<MediaSummaryDto>();
        }

        var tmdbIds = rows.Select(r => r.TmdbId).Distinct().ToList();
        var caches = await db.TmdbCache.AsNoTracking().Where(c => tmdbIds.Contains(c.TmdbId)).ToListAsync(ct).ConfigureAwait(false);
        var map = caches.ToDictionary(c => (c.TmdbId, c.MediaType));

        var summaries = rows.Select(r => map.TryGetValue((r.TmdbId, r.MediaType), out var c)
            ? TmdbService.ToSummary(c)
            : new MediaSummaryDto { TmdbId = r.TmdbId, MediaType = r.MediaType, Title = $"Título #{r.TmdbId}" }).ToList();

        return await _tmdbService.EnrichSummariesAsync(summaries, viewerUserId, ct).ConfigureAwait(false);
    }

    public async Task<CustomListDto> CreateListAsync(Guid userId, CreateCustomListRequest req, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var list = new CustomListEntity
        {
            Id = Guid.NewGuid(),
            OwnerUserId = userId,
            Title = req.Title.Trim(),
            Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
            IsPublic = req.IsPublic,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        db.CustomLists.Add(list);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return await MapListDtoAsync(list, userId, ct).ConfigureAwait(false);
    }

    public async Task<CustomListDto?> AddItemToListAsync(Guid listId, Guid userId, AddCustomListItemRequest req, CancellationToken ct)
    {
        var normType = TmdbService.NormalizeMediaType(req.MediaType);
        await _tmdbService.EnsureCachedAsync(req.TmdbId, normType, ct: ct).ConfigureAwait(false);

        await using var db = _dbFactory.CreateDbContext();
        var list = await db.CustomLists.Include(l => l.Items).FirstOrDefaultAsync(l => l.Id == listId, ct).ConfigureAwait(false);
        if (list is null || !list.OwnerUserId.Equals(userId))
        {
            return null;
        }

        if (!list.Items.Any(i => i.TmdbId == req.TmdbId && i.MediaType == normType))
        {
            list.Items.Add(new CustomListItemEntity
            {
                Id = Guid.NewGuid(),
                ListId = list.Id,
                TmdbId = req.TmdbId,
                MediaType = normType,
                Position = list.Items.Count,
                Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
                AddedAtUtc = DateTime.UtcNow,
            });
            list.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return await MapListDtoAsync(list, userId, ct).ConfigureAwait(false);
    }

    public async Task<bool> RemoveItemFromListAsync(Guid listId, Guid userId, int tmdbId, string mediaType, CancellationToken ct)
    {
        var normType = TmdbService.NormalizeMediaType(mediaType);
        await using var db = _dbFactory.CreateDbContext();
        var list = await db.CustomLists.Include(l => l.Items).FirstOrDefaultAsync(l => l.Id == listId, ct).ConfigureAwait(false);
        if (list is null || !list.OwnerUserId.Equals(userId))
        {
            return false;
        }

        var item = list.Items.FirstOrDefault(i => i.TmdbId == tmdbId && i.MediaType == normType);
        if (item is null)
        {
            return false;
        }

        db.CustomListItems.Remove(item);
        list.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<List<CustomListDto>> GetUserListsAsync(Guid targetUserId, Guid viewerUserId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var entities = await db.CustomLists
            .Include(l => l.Items)
            .AsNoTracking()
            .Where(l => l.OwnerUserId == targetUserId && (l.IsPublic || l.OwnerUserId == viewerUserId))
            .OrderByDescending(l => l.UpdatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var result = new List<CustomListDto>();
        foreach (var l in entities)
        {
            result.Add(await MapListDtoAsync(l, viewerUserId, ct).ConfigureAwait(false));
        }

        return result;
    }

    public async Task<bool> DeleteListAsync(Guid listId, Guid userId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var list = await db.CustomLists.FirstOrDefaultAsync(l => l.Id == listId, ct).ConfigureAwait(false);
        if (list is null || (!list.OwnerUserId.Equals(userId) && !_userLookup.IsAdmin(userId)))
        {
            return false;
        }

        db.CustomLists.Remove(list);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<UserSocialProfileDto> GetUserProfileAsync(Guid targetUserId, Guid viewerUserId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var prefs = await db.UserNotificationPrefs.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == targetUserId, ct).ConfigureAwait(false);

        var participations = await db.WatchSessionParticipants
            .Include(p => p.Session)
            .AsNoTracking()
            .Where(p => p.UserId == targetUserId && p.Session != null)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var sessions = participations.Select(p => p.Session!).OrderByDescending(s => s.WatchedAtUtc).ToList();
        var distinctMovies = sessions.Where(s => s.MediaType == "movie").Select(s => s.TmdbId).Distinct().ToList();
        var distinctSeries = sessions.Where(s => s.MediaType == "tv").Select(s => s.TmdbId).Distinct().ToList();

        var allTmdbIds = sessions.Select(s => s.TmdbId).Distinct().ToList();
        var runtimeMap = await db.TmdbCache
            .AsNoTracking()
            .Where(c => allTmdbIds.Contains(c.TmdbId))
            .ToDictionaryAsync(c => (c.TmdbId, c.MediaType), c => c.RuntimeMinutes ?? (c.MediaType == "tv" ? 45 : 105), ct)
            .ConfigureAwait(false);

        var totalMinutes = sessions.Sum(s => runtimeMap.TryGetValue((s.TmdbId, s.MediaType), out var rt) ? rt : 100);

        var latestRatings = participations
            .Where(p => p.Rating.HasValue)
            .GroupBy(p => (p.Session!.TmdbId, p.Session.MediaType))
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(x => x.RatedAtUtc ?? x.Session!.WatchedAtUtc).First().Rating!.Value);

        var dist = new Dictionary<string, int>();
        for (var r = 0.5; r <= 5.0; r += 0.5)
        {
            dist[r.ToString("0.0", CultureInfo.InvariantCulture)] = 0;
        }

        foreach (var val in latestRatings.Values)
        {
            var key = val.ToString("0.0", CultureInfo.InvariantCulture);
            if (dist.TryGetValue(key, out var count))
            {
                dist[key] = count + 1;
            }
        }

        int? commonTitles = null;
        int? compatibility = null;
        if (!targetUserId.Equals(viewerUserId))
        {
            var viewerParticipations = await db.WatchSessionParticipants
                .Include(p => p.Session)
                .AsNoTracking()
                .Where(p => p.UserId == viewerUserId && p.Session != null)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var targetTitles = sessions.Select(s => (s.TmdbId, s.MediaType)).ToHashSet();
            var viewerTitles = viewerParticipations.Select(p => (p.Session!.TmdbId, p.Session.MediaType)).ToHashSet();
            commonTitles = targetTitles.Intersect(viewerTitles).Count();

            var viewerRatings = viewerParticipations
                .Where(p => p.Rating.HasValue)
                .GroupBy(p => (p.Session!.TmdbId, p.Session.MediaType))
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderByDescending(x => x.RatedAtUtc ?? x.Session!.WatchedAtUtc).First().Rating!.Value);

            var sharedRated = latestRatings.Keys.Intersect(viewerRatings.Keys).ToList();
            if (sharedRated.Count > 0)
            {
                var avgDiff = sharedRated.Average(k => Math.Abs(latestRatings[k] - viewerRatings[k]));
                compatibility = (int)Math.Round(Math.Clamp((1.0 - (avgDiff / 4.5)) * 100.0, 0, 100));
            }
        }

        var recentDiary = await _sessionService.GetDiaryAsync(targetUserId, viewerUserId, 0, 15, ct).ConfigureAwait(false);
        var watchlist = await GetWatchlistAsync(targetUserId, viewerUserId, ct).ConfigureAwait(false);

        var listEntities = await db.CustomLists
            .Include(l => l.Items)
            .AsNoTracking()
            .Where(l => l.OwnerUserId == targetUserId && (l.IsPublic || l.OwnerUserId == viewerUserId))
            .OrderByDescending(l => l.UpdatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var listDtos = new List<CustomListDto>();
        foreach (var l in listEntities)
        {
            listDtos.Add(await MapListDtoAsync(l, viewerUserId, ct).ConfigureAwait(false));
        }

        return new UserSocialProfileDto
        {
            User = _userLookup.GetSummary(targetUserId),
            Bio = prefs?.Bio,
            MoviesWatched = distinctMovies.Count,
            SeriesWatched = distinctSeries.Count,
            TotalSessions = sessions.Count,
            GroupSessionsCount = sessions.Count(s => s.IsGroupSession),
            TotalMinutesWatched = totalMinutes,
            RatingsCount = latestRatings.Count,
            AverageRating = latestRatings.Count > 0 ? Math.Round(latestRatings.Values.Average(), 2) : null,
            RatingDistribution = dist,
            WatchlistCount = watchlist.Count,
            ListsCount = listDtos.Count,
            CommonTitlesWithViewer = commonTitles,
            CompatibilityPercent = compatibility,
            RecentDiary = recentDiary,
            WatchlistPreview = watchlist.Take(12).ToList(),
            Lists = listDtos,
        };
    }

    private async Task<CustomListDto> MapListDtoAsync(CustomListEntity list, Guid viewerUserId, CancellationToken ct)
    {
        var tmdbIds = list.Items.Select(i => i.TmdbId).Distinct().ToList();
        await using var db = _dbFactory.CreateDbContext();
        var caches = tmdbIds.Count > 0
            ? await db.TmdbCache.AsNoTracking().Where(c => tmdbIds.Contains(c.TmdbId)).ToListAsync(ct).ConfigureAwait(false)
            : new List<TmdbCacheEntity>();
        var cacheMap = caches.ToDictionary(c => (c.TmdbId, c.MediaType));

        var summaries = list.Items
            .Select(i => (i.TmdbId, i.MediaType))
            .Distinct()
            .Select(k => cacheMap.TryGetValue(k, out var c)
                ? TmdbService.ToSummary(c)
                : new MediaSummaryDto { TmdbId = k.TmdbId, MediaType = k.MediaType, Title = $"Título #{k.TmdbId}" })
            .ToList();
        var enrichedMap = (await _tmdbService.EnrichSummariesAsync(summaries, viewerUserId, ct).ConfigureAwait(false))
            .ToDictionary(m => (m.TmdbId, m.MediaType));

        return new CustomListDto
        {
            Id = list.Id,
            Owner = _userLookup.GetSummary(list.OwnerUserId),
            Title = list.Title,
            Description = list.Description,
            IsPublic = list.IsPublic,
            ItemCount = list.Items.Count,
            CreatedAtUtc = list.CreatedAtUtc,
            UpdatedAtUtc = list.UpdatedAtUtc,
            Items = list.Items.OrderBy(i => i.Position).Select(i => new CustomListItemDto
            {
                Media = enrichedMap.TryGetValue((i.TmdbId, i.MediaType), out var m)
                    ? m
                    : new MediaSummaryDto { TmdbId = i.TmdbId, MediaType = i.MediaType },
                Position = i.Position,
                Note = i.Note,
                AddedAtUtc = i.AddedAtUtc,
            }).ToList(),
        };
    }
}
