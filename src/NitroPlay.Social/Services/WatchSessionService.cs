using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Services;

public sealed class WatchSessionService
{
    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly TmdbService _tmdbService;
    private readonly UserLookupHelper _userLookup;
    private readonly NotificationDispatcher _notifications;
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<WatchSessionService> _logger;

    public WatchSessionService(
        NitroPlaySocialDbFactory dbFactory,
        TmdbService tmdbService,
        UserLookupHelper userLookup,
        NotificationDispatcher notifications,
        IUserManager userManager,
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        ILogger<WatchSessionService> logger)
    {
        _dbFactory = dbFactory;
        _tmdbService = tmdbService;
        _userLookup = userLookup;
        _notifications = notifications;
        _userManager = userManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _logger = logger;
    }

    public async Task<WatchSessionDto> CreateSessionAsync(Guid creatorUserId, CreateWatchSessionRequest request, CancellationToken ct)
    {
        var mediaType = TmdbService.NormalizeMediaType(request.MediaType);
        var cached = await _tmdbService.EnsureCachedAsync(
            request.TmdbId,
            mediaType,
            request.FallbackTitle,
            request.FallbackPosterPath,
            request.FallbackReleaseYear,
            ct).ConfigureAwait(false);

        var localItem = request.JellyfinItemId.HasValue
            ? _libraryManager.GetItemById(request.JellyfinItemId.Value)
            : _tmdbService.FindLocalItemByTmdbId(request.TmdbId, mediaType);

        var watchedAt = request.WatchedAtUtc?.ToUniversalTime() ?? DateTime.UtcNow;
        var cleanLocation = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        var clampedRating = ClampRating(request.Rating);

        // Deduplicate companions, excluding creator
        var companionIds = (request.CompanionUserIds ?? new List<Guid>())
            .Where(id => !id.Equals(Guid.Empty) && !id.Equals(creatorUserId) && _userManager.GetUserById(id) is not null)
            .Distinct()
            .ToList();

        await using var db = _dbFactory.CreateDbContext();

        var alreadyWatched = await db.WatchSessionParticipants
            .Include(p => p.Session)
            .AnyAsync(p => p.UserId == creatorUserId && p.Session != null && p.Session.TmdbId == request.TmdbId && p.Session.MediaType == mediaType, ct)
            .ConfigureAwait(false);

        var session = new WatchSessionEntity
        {
            Id = Guid.NewGuid(),
            CreatorUserId = creatorUserId,
            TmdbId = request.TmdbId,
            MediaType = mediaType,
            SeasonNumber = request.SeasonNumber,
            EpisodeNumber = request.EpisodeNumber,
            EpisodeTitle = request.EpisodeTitle,
            JellyfinItemId = localItem?.Id ?? request.JellyfinItemId,
            WatchedAtUtc = watchedAt,
            Location = cleanLocation,
            IsRewatch = request.IsRewatch ?? alreadyWatched,
            IsGroupSession = companionIds.Count > 0,
            CreatedAtUtc = DateTime.UtcNow,
        };

        session.Participants.Add(new WatchSessionParticipantEntity
        {
            SessionId = session.Id,
            UserId = creatorUserId,
            Status = "confirmed",
            Rating = clampedRating,
            ReviewText = string.IsNullOrWhiteSpace(request.ReviewText) ? null : request.ReviewText.Trim(),
            HasSpoiler = request.HasSpoiler,
            Liked = request.Liked,
            RatedAtUtc = clampedRating.HasValue || !string.IsNullOrWhiteSpace(request.ReviewText) ? DateTime.UtcNow : null,
        });

        foreach (var friendId in companionIds)
        {
            session.Participants.Add(new WatchSessionParticipantEntity
            {
                SessionId = session.Id,
                UserId = friendId,
                Status = "pending_rating",
            });
        }

        db.WatchSessions.Add(session);

        // Remove from watchlist for all participants if present
        var allParticipantIds = session.Participants.Select(p => p.UserId).ToList();
        var watchlistHits = await db.WatchlistItems
            .Where(w => allParticipantIds.Contains(w.UserId) && w.TmdbId == request.TmdbId && w.MediaType == mediaType)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (watchlistHits.Count > 0)
        {
            db.WatchlistItems.RemoveRange(watchlistHits);
        }

        // Remember location for creator's quick-pick chips
        if (!string.IsNullOrWhiteSpace(cleanLocation))
        {
            await SaveRecentLocationAsync(db, creatorUserId, cleanLocation, ct).ConfigureAwait(false);
        }

        // Dismiss matching pending watch prompt if provided
        if (request.DismissPromptId.HasValue)
        {
            var prompt = await db.PendingWatchPrompts
                .FirstOrDefaultAsync(p => p.Id == request.DismissPromptId.Value && p.UserId == creatorUserId, ct)
                .ConfigureAwait(false);
            if (prompt is not null)
            {
                prompt.IsDismissed = true;
            }
        }
        else
        {
            var matchingPrompts = await db.PendingWatchPrompts
                .Where(p => p.UserId == creatorUserId && !p.IsDismissed && p.TmdbId == request.TmdbId && p.MediaType == mediaType)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var p in matchingPrompts)
            {
                p.IsDismissed = true;
            }
        }

        // Add feed event
        db.ActivityEvents.Add(new ActivityEventEntity
        {
            Id = Guid.NewGuid(),
            ActorUserId = creatorUserId,
            EventType = "watch_session",
            TargetId = session.Id,
            TmdbId = request.TmdbId,
            MediaType = mediaType,
            PayloadJson = JsonSerializer.Serialize(new
            {
                title = cached.Title,
                location = cleanLocation,
                companions = companionIds,
                rating = clampedRating,
            }),
            CreatedAtUtc = DateTime.UtcNow,
        });

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Sync watched status in Jellyfin core for ALL participants (especially tagged friends!)
        if (localItem is not null)
        {
            MarkPlayedInJellyfin(localItem, allParticipantIds, watchedAt, ct);
        }

        // Notify every tagged friend to rate/review the shared session!
        if (companionIds.Count > 0)
        {
            var creatorSummary = _userLookup.GetSummary(creatorUserId);
            var dateLabel = watchedAt.ToLocalTime().ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.InvariantCulture);
            var locationSuffix = string.IsNullOrWhiteSpace(cleanLocation) ? string.Empty : $" em {cleanLocation}";
            var posterUrl = TmdbService.BuildPosterUrl(cached.PosterPath);
            var notifTitle = $"Assistiram juntos: {cached.Title}";
            var notifBody = $"{creatorSummary.Name} registrou que vocês assistiram {cached.Title} juntos em {dateLabel}{locationSuffix}. Já entrou no seu diário — que nota você dá?";
            var actionPath = $"/web/index.html#!/nitroplay/session/{session.Id:N}";

            foreach (var friendId in companionIds)
            {
                await _notifications.NotifyUserAsync(
                    friendId,
                    "tagged_watch",
                    notifTitle,
                    notifBody,
                    actionPath,
                    posterUrl,
                    session.Id,
                    ct).ConfigureAwait(false);
            }
        }

        return await MapSessionDtoAsync(session, cached, creatorUserId, ct).ConfigureAwait(false);
    }

    public async Task<WatchSessionDto?> RateSessionAsync(Guid sessionId, Guid userId, UpdateParticipantRatingRequest request, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var session = await db.WatchSessions
            .Include(s => s.Participants)
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct)
            .ConfigureAwait(false);

        if (session is null)
        {
            return null;
        }

        var participant = session.Participants.FirstOrDefault(p => p.UserId.Equals(userId));
        if (participant is null)
        {
            return null;
        }

        var wasPending = string.Equals(participant.Status, "pending_rating", StringComparison.OrdinalIgnoreCase);
        participant.Status = "confirmed";
        participant.Rating = ClampRating(request.Rating);
        participant.ReviewText = string.IsNullOrWhiteSpace(request.ReviewText) ? null : request.ReviewText.Trim();
        participant.HasSpoiler = request.HasSpoiler;
        participant.Liked = request.Liked;
        participant.RatedAtUtc = DateTime.UtcNow;

        var cached = await _tmdbService.EnsureCachedAsync(session.TmdbId, session.MediaType, ct: ct).ConfigureAwait(false);

        // Emit rating feed event when a tagged friend submits their rating/review
        if (wasPending && !session.CreatorUserId.Equals(userId))
        {
            db.ActivityEvents.Add(new ActivityEventEntity
            {
                Id = Guid.NewGuid(),
                ActorUserId = userId,
                EventType = "rating",
                TargetId = session.Id,
                TmdbId = session.TmdbId,
                MediaType = session.MediaType,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    title = cached.Title,
                    rating = participant.Rating,
                    hasReview = !string.IsNullOrWhiteSpace(participant.ReviewText),
                }),
                CreatedAtUtc = DateTime.UtcNow,
            });
        }

        // Auto-dismiss any pending rating prompt for this session
        var matchingPrompts = await db.PendingWatchPrompts
            .Where(p => p.UserId == userId && !p.IsDismissed && (p.SessionId == sessionId || (p.TmdbId == session.TmdbId && p.MediaType == session.MediaType)))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        foreach (var pr in matchingPrompts)
        {
            pr.IsDismissed = true;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Notify the session creator when a friend evaluates the movie they watched together!
        if (!session.CreatorUserId.Equals(userId) && participant.Rating.HasValue)
        {
            var rater = _userLookup.GetSummary(userId);
            var starsText = $"{participant.Rating.Value:0.#}/5 ★";
            await _notifications.NotifyUserAsync(
                session.CreatorUserId,
                "rating",
                $"{rater.Name} avaliou {cached.Title}",
                $"{rater.Name} deu {starsText} para {cached.Title} que vocês assistiram juntos!",
                $"/web/index.html#!/nitroplay/session/{session.Id:N}",
                TmdbService.BuildPosterUrl(cached.PosterPath),
                session.Id,
                ct).ConfigureAwait(false);
        }

        return await MapSessionDtoAsync(session, cached, userId, ct).ConfigureAwait(false);
    }

    public async Task<WatchSessionDto?> GetSessionAsync(Guid sessionId, Guid currentUserId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var session = await db.WatchSessions
            .Include(s => s.Participants)
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct)
            .ConfigureAwait(false);

        if (session is null)
        {
            return null;
        }

        var cached = await _tmdbService.EnsureCachedAsync(session.TmdbId, session.MediaType, ct: ct).ConfigureAwait(false);
        return await MapSessionDtoAsync(session, cached, currentUserId, ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteSessionAsync(Guid sessionId, Guid currentUserId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var session = await db.WatchSessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct).ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        if (!session.CreatorUserId.Equals(currentUserId) && !_userLookup.IsAdmin(currentUserId))
        {
            return false;
        }

        var events = await db.ActivityEvents.Where(e => e.TargetId == sessionId).ToListAsync(ct).ConfigureAwait(false);
        db.ActivityEvents.RemoveRange(events);
        db.WatchSessions.Remove(session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<List<WatchSessionDto>> GetDiaryAsync(Guid targetUserId, Guid viewerUserId, int skip, int limit, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var sessions = await db.WatchSessions
            .Include(s => s.Participants)
            .Where(s => s.Participants.Any(p => p.UserId == targetUserId))
            .OrderByDescending(s => s.WatchedAtUtc)
            .Skip(Math.Max(0, skip))
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return await MapSessionListAsync(sessions, viewerUserId, ct).ConfigureAwait(false);
    }

    public async Task<List<PendingWatchPromptDto>> GetPendingPromptsAsync(Guid userId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var prompts = await db.PendingWatchPrompts
            .Where(p => p.UserId == userId && !p.IsDismissed)
            .OrderByDescending(p => p.FinishedAtUtc)
            .Take(10)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return prompts.Select(p => new PendingWatchPromptDto
        {
            Id = p.Id,
            TmdbId = p.TmdbId,
            MediaType = p.MediaType,
            SeasonNumber = p.SeasonNumber,
            EpisodeNumber = p.EpisodeNumber,
            Title = p.Title,
            PosterUrl = TmdbService.BuildPosterUrl(p.PosterPath),
            JellyfinItemId = p.JellyfinItemId,
            FinishedAtUtc = p.FinishedAtUtc,
            SessionId = p.SessionId,
            Location = p.Location,
            CompanionsSummary = p.CompanionsSummary,
        }).ToList();
    }

    public async Task DismissPromptAsync(Guid promptId, Guid userId, CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var prompt = await db.PendingWatchPrompts
            .FirstOrDefaultAsync(p => p.Id == promptId && p.UserId == userId, ct)
            .ConfigureAwait(false);
        if (prompt is not null)
        {
            prompt.IsDismissed = true;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task AutoRecordFromPlaybackAsync(
        Guid userId,
        int tmdbId,
        string mediaType,
        string displayTitle,
        string? fallbackTitle,
        string? posterPath,
        int? releaseYear,
        Guid jellyfinItemId,
        int? seasonNumber,
        int? episodeNumber,
        string? episodeTitle,
        List<Guid> companionUserIds,
        string locationLabel,
        CancellationToken ct)
    {
        var normType = TmdbService.NormalizeMediaType(mediaType);
        await using (var checkDb = _dbFactory.CreateDbContext())
        {
            // Avoid duplicate auto-recorded sessions for the same title/episode within 3 hours
            var cutoff = DateTime.UtcNow.AddHours(-3);
            var alreadyLoggedRecently = await checkDb.WatchSessions
                .AnyAsync(
                    s => s.CreatorUserId == userId
                        && s.TmdbId == tmdbId
                        && s.MediaType == normType
                        && s.SeasonNumber == seasonNumber
                        && s.EpisodeNumber == episodeNumber
                        && s.WatchedAtUtc > cutoff,
                    ct)
                .ConfigureAwait(false);

            if (alreadyLoggedRecently)
            {
                return;
            }
        }

        // Automatically create the WatchSession with exact timestamp, device location, and active companions!
        var created = await CreateSessionAsync(
            userId,
            new CreateWatchSessionRequest
            {
                TmdbId = tmdbId,
                MediaType = normType,
                SeasonNumber = seasonNumber,
                EpisodeNumber = episodeNumber,
                EpisodeTitle = episodeTitle,
                JellyfinItemId = jellyfinItemId,
                WatchedAtUtc = DateTime.UtcNow,
                Location = locationLabel,
                CompanionUserIds = companionUserIds,
                FallbackTitle = fallbackTitle ?? displayTitle,
                FallbackPosterPath = posterPath,
                FallbackReleaseYear = releaseYear,
            },
            ct).ConfigureAwait(false);

        // Create a lightweight, optional 1-click star-rating prompt pointing to the ALREADY saved session
        var companionNames = created.Participants
            .Where(p => !p.User.Id.Equals(userId))
            .Select(p => p.User.Name)
            .ToList();
        var companionsSummary = companionNames.Count > 0 ? string.Join(", ", companionNames) : null;

        await using var db = _dbFactory.CreateDbContext();
        var promptCutoff = DateTime.UtcNow.AddHours(-3);
        var promptExists = await db.PendingWatchPrompts
            .AnyAsync(p => p.UserId == userId && !p.IsDismissed && p.SessionId == created.Id && p.FinishedAtUtc > promptCutoff, ct)
            .ConfigureAwait(false);

        if (!promptExists)
        {
            db.PendingWatchPrompts.Add(new PendingWatchPromptEntity
            {
                UserId = userId,
                TmdbId = tmdbId,
                MediaType = normType,
                SeasonNumber = seasonNumber,
                EpisodeNumber = episodeNumber,
                Title = displayTitle,
                PosterPath = posterPath,
                JellyfinItemId = jellyfinItemId,
                FinishedAtUtc = DateTime.UtcNow,
                SessionId = created.Id,
                Location = locationLabel,
                CompanionsSummary = companionsSummary,
            });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task RecordPendingPromptFromPlaybackAsync(
        Guid userId,
        int tmdbId,
        string mediaType,
        string title,
        string? posterPath,
        Guid jellyfinItemId,
        int? seasonNumber,
        int? episodeNumber,
        CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var normType = TmdbService.NormalizeMediaType(mediaType);

        // Avoid duplicate prompts for the same title within 6 hours
        var cutoff = DateTime.UtcNow.AddHours(-6);
        var exists = await db.PendingWatchPrompts
            .AnyAsync(p => p.UserId == userId && !p.IsDismissed && p.TmdbId == tmdbId && p.MediaType == normType && p.FinishedAtUtc > cutoff, ct)
            .ConfigureAwait(false);

        if (exists)
        {
            return;
        }

        db.PendingWatchPrompts.Add(new PendingWatchPromptEntity
        {
            UserId = userId,
            TmdbId = tmdbId,
            MediaType = normType,
            SeasonNumber = seasonNumber,
            EpisodeNumber = episodeNumber,
            Title = title,
            PosterPath = posterPath,
            JellyfinItemId = jellyfinItemId,
            FinishedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<List<WatchSessionDto>> MapSessionListAsync(List<WatchSessionEntity> sessions, Guid viewerUserId, CancellationToken ct)
    {
        if (sessions.Count == 0)
        {
            return new List<WatchSessionDto>();
        }

        var keys = sessions.Select(s => (s.TmdbId, s.MediaType)).Distinct().ToList();
        var tmdbIds = keys.Select(k => k.TmdbId).Distinct().ToList();

        await using var db = _dbFactory.CreateDbContext();
        var cacheRows = await db.TmdbCache
            .AsNoTracking()
            .Where(c => tmdbIds.Contains(c.TmdbId))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var summaryList = new List<MediaSummaryDto>();
        var cacheMap = cacheRows.ToDictionary(c => (c.TmdbId, c.MediaType));

        foreach (var k in keys)
        {
            if (cacheMap.TryGetValue(k, out var entity))
            {
                summaryList.Add(TmdbService.ToSummary(entity));
            }
            else
            {
                summaryList.Add(new MediaSummaryDto
                {
                    TmdbId = k.TmdbId,
                    MediaType = k.MediaType,
                    Title = $"Título #{k.TmdbId}",
                });
            }
        }

        var enriched = await _tmdbService.EnrichSummariesAsync(summaryList, viewerUserId, ct).ConfigureAwait(false);
        var enrichedMap = enriched.ToDictionary(m => (m.TmdbId, m.MediaType));

        return sessions.Select(s =>
        {
            enrichedMap.TryGetValue((s.TmdbId, s.MediaType), out var media);
            return new WatchSessionDto
            {
                Id = s.Id,
                Creator = _userLookup.GetSummary(s.CreatorUserId),
                Media = media ?? new MediaSummaryDto { TmdbId = s.TmdbId, MediaType = s.MediaType },
                SeasonNumber = s.SeasonNumber,
                EpisodeNumber = s.EpisodeNumber,
                EpisodeTitle = s.EpisodeTitle,
                WatchedAtUtc = s.WatchedAtUtc,
                Location = s.Location,
                IsRewatch = s.IsRewatch,
                IsGroupSession = s.IsGroupSession,
                CreatedAtUtc = s.CreatedAtUtc,
                Participants = s.Participants.Select(p => new WatchSessionParticipantDto
                {
                    User = _userLookup.GetSummary(p.UserId),
                    Status = p.Status,
                    Rating = p.Rating,
                    ReviewText = p.ReviewText,
                    HasSpoiler = p.HasSpoiler,
                    Liked = p.Liked,
                    RatedAtUtc = p.RatedAtUtc,
                }).ToList(),
            };
        }).ToList();
    }

    private async Task<WatchSessionDto> MapSessionDtoAsync(WatchSessionEntity session, TmdbCacheEntity cached, Guid viewerUserId, CancellationToken ct)
    {
        var summary = (await _tmdbService.EnrichSummariesAsync(new List<MediaSummaryDto> { TmdbService.ToSummary(cached) }, viewerUserId, ct).ConfigureAwait(false)).First();
        return new WatchSessionDto
        {
            Id = session.Id,
            Creator = _userLookup.GetSummary(session.CreatorUserId),
            Media = summary,
            SeasonNumber = session.SeasonNumber,
            EpisodeNumber = session.EpisodeNumber,
            EpisodeTitle = session.EpisodeTitle,
            WatchedAtUtc = session.WatchedAtUtc,
            Location = session.Location,
            IsRewatch = session.IsRewatch,
            IsGroupSession = session.IsGroupSession,
            CreatedAtUtc = session.CreatedAtUtc,
            Participants = session.Participants.Select(p => new WatchSessionParticipantDto
            {
                User = _userLookup.GetSummary(p.UserId),
                Status = p.Status,
                Rating = p.Rating,
                ReviewText = p.ReviewText,
                HasSpoiler = p.HasSpoiler,
                Liked = p.Liked,
                RatedAtUtc = p.RatedAtUtc,
            }).ToList(),
        };
    }

    private void MarkPlayedInJellyfin(BaseItem item, List<Guid> userIds, DateTime watchedAtUtc, CancellationToken ct)
    {
        foreach (var uid in userIds)
        {
            try
            {
                var user = _userManager.GetUserById(uid);
                if (user is null)
                {
                    continue;
                }

                var userData = _userDataManager.GetUserData(user, item);
                if (userData is null)
                {
                    continue;
                }

                userData.Played = true;
                userData.PlaybackPositionTicks = 0;
                userData.LastPlayedDate = watchedAtUtc;
                userData.PlayCount = Math.Max(1, userData.PlayCount + 1);
                _userDataManager.SaveUserData(user, item, userData, UserDataSaveReason.UpdateUserData, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not sync Jellyfin watched status for user {UserId} on item {ItemId}", uid, item.Id);
            }
        }
    }

    private static async Task SaveRecentLocationAsync(NitroPlaySocialDbContext db, Guid userId, string location, CancellationToken ct)
    {
        var prefs = await db.UserNotificationPrefs.FirstOrDefaultAsync(x => x.UserId == userId, ct).ConfigureAwait(false);
        if (prefs is null)
        {
            prefs = new UserNotificationPrefsEntity
            {
                UserId = userId,
                SavedLocationsJson = JsonSerializer.Serialize(new List<string> { location, "Em casa", "Cinema" }.Distinct(StringComparer.OrdinalIgnoreCase).ToList()),
            };
            db.UserNotificationPrefs.Add(prefs);
            return;
        }

        List<string> list;
        try
        {
            list = JsonSerializer.Deserialize<List<string>>(prefs.SavedLocationsJson) ?? new List<string>();
        }
        catch
        {
            list = new List<string>();
        }

        if (!list.Any(x => string.Equals(x, location, StringComparison.OrdinalIgnoreCase)))
        {
            list.Insert(0, location);
            if (list.Count > 12)
            {
                list = list.Take(12).ToList();
            }

            prefs.SavedLocationsJson = JsonSerializer.Serialize(list);
        }
    }

    public static double? ClampRating(double? rating)
    {
        if (!rating.HasValue)
        {
            return null;
        }

        var val = rating.Value;
        // If caller sent 0..10 scale (> 5), normalize to 0.5..5.0
        if (val > 5.0)
        {
            val /= 2.0;
        }

        val = Math.Clamp(val, 0.5, 5.0);
        return Math.Round(val * 2.0, MidpointRounding.AwayFromZero) / 2.0;
    }
}
