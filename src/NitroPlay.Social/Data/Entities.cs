using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace NitroPlay.Social.Data;

[Table("tmdb_cache")]
public sealed class TmdbCacheEntity
{
    public int TmdbId { get; set; }

    [MaxLength(16)]
    public string MediaType { get; set; } = "movie"; // "movie" | "tv"

    [MaxLength(512)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(512)]
    public string? OriginalTitle { get; set; }

    public string? Overview { get; set; }

    [MaxLength(256)]
    public string? PosterPath { get; set; }

    [MaxLength(256)]
    public string? BackdropPath { get; set; }

    public int? ReleaseYear { get; set; }

    public int? RuntimeMinutes { get; set; }

    public double? VoteAverage { get; set; }

    public string? GenresJson { get; set; }

    public string? MetadataJson { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("watch_sessions")]
public sealed class WatchSessionEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CreatorUserId { get; set; }

    public int TmdbId { get; set; }

    [MaxLength(16)]
    public string MediaType { get; set; } = "movie"; // "movie" | "tv"

    public int? SeasonNumber { get; set; }

    public int? EpisodeNumber { get; set; }

    [MaxLength(512)]
    public string? EpisodeTitle { get; set; }

    public Guid? JellyfinItemId { get; set; }

    public DateTime WatchedAtUtc { get; set; } = DateTime.UtcNow;

    [MaxLength(200)]
    public string? Location { get; set; }

    public bool IsRewatch { get; set; }

    public bool IsGroupSession { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<WatchSessionParticipantEntity> Participants { get; set; } = new();
}

[Table("watch_session_participants")]
public sealed class WatchSessionParticipantEntity
{
    public Guid SessionId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>
    /// "confirmed" | "pending_rating"
    /// </summary>
    [MaxLength(32)]
    public string Status { get; set; } = "confirmed";

    /// <summary>
    /// Stored on a 0.5..5.0 scale (half-star steps). Multiply by 2 for 1..10 scale display.
    /// </summary>
    public double? Rating { get; set; }

    public string? ReviewText { get; set; }

    public bool HasSpoiler { get; set; }

    public bool Liked { get; set; }

    public DateTime? RatedAtUtc { get; set; }

    public WatchSessionEntity? Session { get; set; }
}

[Table("pending_watch_prompts")]
public sealed class PendingWatchPromptEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    public int TmdbId { get; set; }

    [MaxLength(16)]
    public string MediaType { get; set; } = "movie";

    public int? SeasonNumber { get; set; }

    public int? EpisodeNumber { get; set; }

    [MaxLength(512)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(256)]
    public string? PosterPath { get; set; }

    public Guid? JellyfinItemId { get; set; }

    public DateTime FinishedAtUtc { get; set; } = DateTime.UtcNow;

    public bool IsDismissed { get; set; }

    public Guid? SessionId { get; set; }

    [MaxLength(200)]
    public string? Location { get; set; }

    [MaxLength(500)]
    public string? CompanionsSummary { get; set; }
}

[Table("watchlist_items")]
public sealed class WatchlistItemEntity
{
    public Guid UserId { get; set; }

    public int TmdbId { get; set; }

    [MaxLength(16)]
    public string MediaType { get; set; } = "movie";

    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("custom_lists")]
public sealed class CustomListEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OwnerUserId { get; set; }

    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string? Description { get; set; }

    public bool IsPublic { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<CustomListItemEntity> Items { get; set; } = new();
}

[Table("custom_list_items")]
public sealed class CustomListItemEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ListId { get; set; }

    public int TmdbId { get; set; }

    [MaxLength(16)]
    public string MediaType { get; set; } = "movie";

    public int Position { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;

    public CustomListEntity? List { get; set; }
}

[Table("media_requests")]
public sealed class MediaRequestEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public int TmdbId { get; set; }

    [MaxLength(16)]
    public string MediaType { get; set; } = "movie";

    public string? SeasonsJson { get; set; }

    public Guid RequestedByUserId { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    /// <summary>
    /// "pending" | "approved" | "available" | "declined"
    /// </summary>
    [MaxLength(32)]
    public string Status { get; set; } = "pending";

    [MaxLength(500)]
    public string? AdminNote { get; set; }

    public Guid? FulfilledJellyfinItemId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<MediaRequestVoteEntity> Votes { get; set; } = new();
}

[Table("media_request_votes")]
public sealed class MediaRequestVoteEntity
{
    public Guid RequestId { get; set; }

    public Guid UserId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public MediaRequestEntity? Request { get; set; }
}

[Table("activity_events")]
public sealed class ActivityEventEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ActorUserId { get; set; }

    /// <summary>
    /// "watch_session" | "rating" | "request" | "request_available" | "list"
    /// </summary>
    [MaxLength(32)]
    public string EventType { get; set; } = "watch_session";

    public Guid TargetId { get; set; }

    public int? TmdbId { get; set; }

    [MaxLength(16)]
    public string? MediaType { get; set; }

    public string PayloadJson { get; set; } = "{}";

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<ActivityReactionEntity> Reactions { get; set; } = new();

    public List<ActivityCommentEntity> Comments { get; set; } = new();
}

[Table("activity_reactions")]
public sealed class ActivityReactionEntity
{
    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    [MaxLength(16)]
    public string Emoji { get; set; } = "❤️";

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ActivityEventEntity? Event { get; set; }
}

[Table("activity_comments")]
public sealed class ActivityCommentEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    [MaxLength(2000)]
    public string Body { get; set; } = string.Empty;

    public bool HasSpoiler { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ActivityEventEntity? Event { get; set; }
}

[Table("notifications")]
public sealed class NotificationEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    /// <summary>
    /// "tagged_watch" | "rate_reminder" | "request_new" | "request_available" | "reaction" | "comment"
    /// </summary>
    [MaxLength(32)]
    public string Type { get; set; } = string.Empty;

    [MaxLength(256)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string Body { get; set; } = string.Empty;

    [MaxLength(512)]
    public string? ActionUrl { get; set; }

    [MaxLength(512)]
    public string? PosterUrl { get; set; }

    public Guid? ReferenceId { get; set; }

    public bool IsRead { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("user_notification_prefs")]
public sealed class UserNotificationPrefsEntity
{
    [Key]
    public Guid UserId { get; set; }

    [MaxLength(256)]
    public string? Email { get; set; }

    [MaxLength(128)]
    public string? TelegramChatId { get; set; }

    [MaxLength(64)]
    public string? WhatsAppPhone { get; set; }

    [MaxLength(512)]
    public string? WebhookUrl { get; set; }

    public bool NotifyInApp { get; set; } = true;

    public bool NotifyEmail { get; set; } = true;

    public bool NotifyExternal { get; set; } = true;

    /// <summary>
    /// "stars_5" | "score_10"
    /// </summary>
    [MaxLength(16)]
    public string RatingScale { get; set; } = "stars_5";

    public string SavedLocationsJson { get; set; } = "[\"Em casa\",\"Cinema\"]";

    public string? Bio { get; set; }

    public string? FavoriteTmdbIdsJson { get; set; }
}

[Table("social_admin_settings")]
public sealed class SocialAdminSettingsEntity
{
    [Key]
    public int Id { get; set; } = 1;

    [MaxLength(512)]
    public string? PublicBaseUrl { get; set; } = "https://nitroplay.c-lot.co";

    [MaxLength(512)]
    public string? TmdbApiKey { get; set; }

    [MaxLength(16)]
    public string TmdbLanguage { get; set; } = "pt-BR";

    // SMTP Email settings
    public bool SmtpEnabled { get; set; }

    [MaxLength(256)]
    public string? SmtpHost { get; set; }

    public int SmtpPort { get; set; } = 587;

    public bool SmtpUseSsl { get; set; } = true;

    [MaxLength(256)]
    public string? SmtpUsername { get; set; }

    [MaxLength(512)]
    public string? SmtpPassword { get; set; }

    [MaxLength(256)]
    public string? SmtpFromEmail { get; set; }

    [MaxLength(128)]
    public string? SmtpFromName { get; set; } = "NitroPlay";

    // Telegram Bot settings
    public bool TelegramEnabled { get; set; }

    [MaxLength(256)]
    public string? TelegramBotToken { get; set; }

    [MaxLength(128)]
    public string? TelegramAdminChatId { get; set; }

    // WhatsApp (Evolution API) settings
    public bool EvolutionApiEnabled { get; set; }

    [MaxLength(512)]
    public string? EvolutionApiUrl { get; set; }

    [MaxLength(256)]
    public string? EvolutionApiKey { get; set; }

    [MaxLength(128)]
    public string? EvolutionInstanceName { get; set; }

    [MaxLength(64)]
    public string? AdminWhatsAppPhone { get; set; }

    // Generic Webhook (Discord / n8n / Make / custom)
    public bool WebhookEnabled { get; set; }

    [MaxLength(512)]
    public string? AdminWebhookUrl { get; set; }

    // Trakt integration (optional client id for API import)
    [MaxLength(256)]
    public string? TraktClientId { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("device_locations")]
public sealed class DeviceLocationEntity
{
    [Key]
    [MaxLength(256)]
    public string DeviceId { get; set; } = string.Empty;

    [MaxLength(256)]
    public string? DefaultDeviceName { get; set; }

    [MaxLength(200)]
    public string? CustomLocationName { get; set; }

    [MaxLength(128)]
    public string? ClientName { get; set; }

    public Guid? LastUserId { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

[Table("active_watch_rooms")]
public sealed class ActiveWatchRoomEntity
{
    public Guid UserId { get; set; }

    [MaxLength(256)]
    public string DeviceId { get; set; } = string.Empty;

    public string CompanionUserIdsJson { get; set; } = "[]";

    [MaxLength(256)]
    public string? DeviceName { get; set; }

    [MaxLength(200)]
    public string? LocationLabel { get; set; }

    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime ExpiresAtUtc { get; set; } = DateTime.UtcNow.AddHours(12);
}
