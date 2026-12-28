using System;
using System.Collections.Generic;

namespace NitroPlay.Social.Models;

public sealed class UserSummaryDto
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool IsAdmin { get; set; }

    public string AvatarUrl { get; set; } = string.Empty;
}

public sealed class MediaSummaryDto
{
    public int TmdbId { get; set; }

    public string MediaType { get; set; } = "movie";

    public string Title { get; set; } = string.Empty;

    public string? OriginalTitle { get; set; }

    public string? Overview { get; set; }

    public string? PosterUrl { get; set; }

    public string? BackdropUrl { get; set; }

    public int? ReleaseYear { get; set; }

    public int? RuntimeMinutes { get; set; }

    public double? TmdbRating { get; set; }

    public List<string> Genres { get; set; } = new();

    public bool IsAvailableInLibrary { get; set; }

    public Guid? JellyfinItemId { get; set; }

    public MediaRequestDto? ActiveRequest { get; set; }

    public double? FriendsAverageRating { get; set; }

    public int FriendsWatchedCount { get; set; }
}

public sealed class CatalogDetailDto
{
    public MediaSummaryDto Media { get; set; } = new();

    public string? Tagline { get; set; }

    public string? Status { get; set; }

    public string? Certification { get; set; }

    public string? ReleaseDate { get; set; }

    public string? OriginalLanguage { get; set; }

    public long? Budget { get; set; }

    public long? Revenue { get; set; }

    public int? VoteCount { get; set; }

    public string? ImdbId { get; set; }

    public int? NumberOfSeasons { get; set; }

    public int? NumberOfEpisodes { get; set; }

    public List<string> Directors { get; set; } = new();

    public List<string> Writers { get; set; } = new();

    public List<string> Studios { get; set; } = new();

    public List<string> Countries { get; set; } = new();

    public List<string> Keywords { get; set; } = new();

    public List<CastMemberDto> Cast { get; set; } = new();

    public List<MediaVideoDto> Trailers { get; set; } = new();

    public List<SeasonSummaryDto> Seasons { get; set; } = new();

    public List<MediaSummaryDto> Recommendations { get; set; } = new();

    public List<MediaSummaryDto> Similar { get; set; } = new();

    public bool InMyWatchlist { get; set; }

    public double? MyLatestRating { get; set; }

    public int MyWatchCount { get; set; }

    public List<WatchSessionDto> FriendsSessions { get; set; } = new();

    public List<FriendRatingSummaryDto> FriendsRatings { get; set; } = new();
}

public sealed class MediaVideoDto
{
    public string Key { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Site { get; set; } = "YouTube";

    public string Type { get; set; } = "Trailer";

    public string Url { get; set; } = string.Empty;
}

public sealed class CastMemberDto
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Character { get; set; }

    public string? ProfileUrl { get; set; }
}

public sealed class SeasonSummaryDto
{
    public int SeasonNumber { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Overview { get; set; }

    public int EpisodeCount { get; set; }

    public string? PosterUrl { get; set; }

    public string? AirDate { get; set; }
}

public sealed class FriendRatingSummaryDto
{
    public UserSummaryDto User { get; set; } = new();

    public double? Rating { get; set; }

    public string? ReviewText { get; set; }

    public bool HasSpoiler { get; set; }

    public bool Liked { get; set; }

    public DateTime WatchedAtUtc { get; set; }

    public string? Location { get; set; }

    public Guid SessionId { get; set; }
}

public sealed class CreateWatchSessionRequest
{
    public int TmdbId { get; set; }

    public string MediaType { get; set; } = "movie";

    public int? SeasonNumber { get; set; }

    public int? EpisodeNumber { get; set; }

    public string? EpisodeTitle { get; set; }

    public Guid? JellyfinItemId { get; set; }

    public DateTime? WatchedAtUtc { get; set; }

    public string? Location { get; set; }

    public bool? IsRewatch { get; set; }

    public List<Guid> CompanionUserIds { get; set; } = new();

    /// <summary>
    /// 0.5..5.0 (half-star increments).
    /// </summary>
    public double? Rating { get; set; }

    public string? ReviewText { get; set; }

    public bool HasSpoiler { get; set; }

    public bool Liked { get; set; }

    public Guid? DismissPromptId { get; set; }

    /// <summary>
    /// Optional fallback metadata when TMDB API key is not configured yet.
    /// </summary>
    public string? FallbackTitle { get; set; }

    public string? FallbackPosterPath { get; set; }

    public int? FallbackReleaseYear { get; set; }
}

public sealed class UpdateParticipantRatingRequest
{
    public double? Rating { get; set; }

    public string? ReviewText { get; set; }

    public bool HasSpoiler { get; set; }

    public bool Liked { get; set; }
}

public sealed class WatchSessionDto
{
    public Guid Id { get; set; }

    public UserSummaryDto Creator { get; set; } = new();

    public MediaSummaryDto Media { get; set; } = new();

    public int? SeasonNumber { get; set; }

    public int? EpisodeNumber { get; set; }

    public string? EpisodeTitle { get; set; }

    public DateTime WatchedAtUtc { get; set; }

    public string? Location { get; set; }

    public bool IsRewatch { get; set; }

    public bool IsGroupSession { get; set; }

    public List<WatchSessionParticipantDto> Participants { get; set; } = new();

    public DateTime CreatedAtUtc { get; set; }
}

public sealed class WatchSessionParticipantDto
{
    public UserSummaryDto User { get; set; } = new();

    public string Status { get; set; } = "confirmed";

    public double? Rating { get; set; }

    public string? ReviewText { get; set; }

    public bool HasSpoiler { get; set; }

    public bool Liked { get; set; }

    public DateTime? RatedAtUtc { get; set; }
}

public sealed class PendingWatchPromptDto
{
    public Guid Id { get; set; }

    public int TmdbId { get; set; }

    public string MediaType { get; set; } = "movie";

    public int? SeasonNumber { get; set; }

    public int? EpisodeNumber { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? PosterUrl { get; set; }

    public Guid? JellyfinItemId { get; set; }

    public DateTime FinishedAtUtc { get; set; }

    public Guid? SessionId { get; set; }

    public string? Location { get; set; }

    public string? CompanionsSummary { get; set; }
}

public sealed class CreateMediaRequestDto
{
    public int TmdbId { get; set; }

    public string MediaType { get; set; } = "movie";

    public List<int>? Seasons { get; set; }

    public string? Note { get; set; }
}

public sealed class UpdateMediaRequestStatusDto
{
    /// <summary>
    /// "pending" | "approved" | "available" | "declined"
    /// </summary>
    public string Status { get; set; } = "approved";

    public string? AdminNote { get; set; }

    public Guid? FulfilledJellyfinItemId { get; set; }
}

public sealed class MediaRequestDto
{
    public Guid Id { get; set; }

    public MediaSummaryDto Media { get; set; } = new();

    public List<int>? Seasons { get; set; }

    public UserSummaryDto RequestedBy { get; set; } = new();

    public string? Note { get; set; }

    public string Status { get; set; } = "pending";

    public string? AdminNote { get; set; }

    public Guid? FulfilledJellyfinItemId { get; set; }

    public int VoteCount { get; set; }

    public bool HasMyVote { get; set; }

    public List<UserSummaryDto> Voters { get; set; } = new();

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class ActivityFeedItemDto
{
    public Guid Id { get; set; }

    public UserSummaryDto Actor { get; set; } = new();

    public string EventType { get; set; } = string.Empty;

    public Guid TargetId { get; set; }

    public MediaSummaryDto? Media { get; set; }

    public WatchSessionDto? Session { get; set; }

    public MediaRequestDto? Request { get; set; }

    public Dictionary<string, int> ReactionCounts { get; set; } = new();

    public string? MyReaction { get; set; }

    public List<ActivityCommentDto> Comments { get; set; } = new();

    public DateTime CreatedAtUtc { get; set; }
}

public sealed class ActivityCommentDto
{
    public Guid Id { get; set; }

    public UserSummaryDto User { get; set; } = new();

    public string Body { get; set; } = string.Empty;

    public bool HasSpoiler { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

public sealed class AddReactionRequest
{
    public string Emoji { get; set; } = "❤️";
}

public sealed class AddCommentRequest
{
    public string Body { get; set; } = string.Empty;

    public bool HasSpoiler { get; set; }
}

public sealed class NotificationDto
{
    public Guid Id { get; set; }

    public string Type { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public string? ActionUrl { get; set; }

    public string? PosterUrl { get; set; }

    public Guid? ReferenceId { get; set; }

    public bool IsRead { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

public sealed class NotificationListResponse
{
    public int UnreadCount { get; set; }

    public List<NotificationDto> Items { get; set; } = new();
}

public sealed class UserNotificationPrefsDto
{
    public string? Email { get; set; }

    public string? TelegramChatId { get; set; }

    public string? WhatsAppPhone { get; set; }

    public string? WebhookUrl { get; set; }

    public bool NotifyInApp { get; set; } = true;

    public bool NotifyEmail { get; set; } = true;

    public bool NotifyExternal { get; set; } = true;

    public string RatingScale { get; set; } = "stars_5";

    public List<string> SavedLocations { get; set; } = new();

    public string? Bio { get; set; }
}

public sealed class UserSocialProfileDto
{
    public UserSummaryDto User { get; set; } = new();

    public string? Bio { get; set; }

    public int MoviesWatched { get; set; }

    public int SeriesWatched { get; set; }

    public int TotalSessions { get; set; }

    public int GroupSessionsCount { get; set; }

    public int TotalMinutesWatched { get; set; }

    public int RatingsCount { get; set; }

    public double? AverageRating { get; set; }

    public Dictionary<string, int> RatingDistribution { get; set; } = new();

    public int WatchlistCount { get; set; }

    public int ListsCount { get; set; }

    public int? CommonTitlesWithViewer { get; set; }

    public int? CompatibilityPercent { get; set; }

    public List<WatchSessionDto> RecentDiary { get; set; } = new();

    public List<MediaSummaryDto> WatchlistPreview { get; set; } = new();

    public List<CustomListDto> Lists { get; set; } = new();
}

public sealed class CustomListDto
{
    public Guid Id { get; set; }

    public UserSummaryDto Owner { get; set; } = new();

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public bool IsPublic { get; set; }

    public int ItemCount { get; set; }

    public List<CustomListItemDto> Items { get; set; } = new();

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class CustomListItemDto
{
    public MediaSummaryDto Media { get; set; } = new();

    public int Position { get; set; }

    public string? Note { get; set; }

    public DateTime AddedAtUtc { get; set; }
}

public sealed class CreateCustomListRequest
{
    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public bool IsPublic { get; set; } = true;
}

public sealed class AddCustomListItemRequest
{
    public int TmdbId { get; set; }

    public string MediaType { get; set; } = "movie";

    public string? Note { get; set; }
}

public sealed class TraktImportRequest
{
    /// <summary>
    /// Optional public Trakt username (uses configured TraktClientId to fetch watched/ratings/watchlist).
    /// </summary>
    public string? TraktUsername { get; set; }

    /// <summary>
    /// Optional manual entries parsed from Trakt JSON/CSV export.
    /// </summary>
    public List<TraktImportItemDto> Items { get; set; } = new();
}

public sealed class TraktImportItemDto
{
    public int TmdbId { get; set; }

    public string MediaType { get; set; } = "movie";

    public string? Title { get; set; }

    public int? ReleaseYear { get; set; }

    public DateTime? WatchedAtUtc { get; set; }

    /// <summary>
    /// Trakt 1..10 rating (automatically converted to 0.5..5.0 if > 5).
    /// </summary>
    public double? Rating { get; set; }

    public bool AddToWatchlistOnly { get; set; }
}

public sealed class TraktImportResultDto
{
    public int SessionsImported { get; set; }

    public int RatingsImported { get; set; }

    public int WatchlistImported { get; set; }

    public int SkippedDuplicates { get; set; }

    public List<string> Warnings { get; set; } = new();
}

public sealed class SocialAdminSettingsDto
{
    public string? PublicBaseUrl { get; set; }

    public string? TmdbApiKey { get; set; }

    public bool HasTmdbApiKey { get; set; }

    public string TmdbLanguage { get; set; } = "pt-BR";

    public bool SmtpEnabled { get; set; }

    public string? SmtpHost { get; set; }

    public int SmtpPort { get; set; } = 587;

    public bool SmtpUseSsl { get; set; } = true;

    public string? SmtpUsername { get; set; }

    public string? SmtpPassword { get; set; }

    public bool HasSmtpPassword { get; set; }

    public string? SmtpFromEmail { get; set; }

    public string? SmtpFromName { get; set; }

    public bool TelegramEnabled { get; set; }

    public string? TelegramBotToken { get; set; }

    public bool HasTelegramBotToken { get; set; }

    public string? TelegramAdminChatId { get; set; }

    public bool EvolutionApiEnabled { get; set; }

    public string? EvolutionApiUrl { get; set; }

    public string? EvolutionApiKey { get; set; }

    public bool HasEvolutionApiKey { get; set; }

    public string? EvolutionInstanceName { get; set; }

    public string? AdminWhatsAppPhone { get; set; }

    public bool WebhookEnabled { get; set; }

    public string? AdminWebhookUrl { get; set; }

    public string? TraktClientId { get; set; }
}

public sealed class DiscoverHomeDto
{
    public bool TmdbConfigured { get; set; }

    public List<MediaSummaryDto> Trending { get; set; } = new();

    public List<MediaSummaryDto> PopularMovies { get; set; } = new();

    public List<MediaSummaryDto> PopularSeries { get; set; } = new();

    public List<MediaSummaryDto> UpcomingMovies { get; set; } = new();

    public List<MediaSummaryDto> TopRatedMovies { get; set; } = new();

    public List<MediaSummaryDto> TopRatedSeries { get; set; } = new();
}

public sealed class NitroPlayStatusDto
{
    public bool Enabled { get; set; } = true;

    public string Module { get; set; } = "NitroPlay.Social";

    public string Version { get; set; } = "1.0.0";
}

public sealed class WatchlistToggleResultDto
{
    public bool InWatchlist { get; set; }
}

public sealed class ActiveWatchRoomDto
{
    public string DeviceId { get; set; } = string.Empty;

    public string? DeviceName { get; set; }

    public string LocationLabel { get; set; } = string.Empty;

    public bool IsCustomLocation { get; set; }

    public bool IsActive { get; set; }

    public List<Guid> CompanionUserIds { get; set; } = new();

    public List<UserSummaryDto> Companions { get; set; } = new();

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? ExpiresAtUtc { get; set; }
}

public sealed class UpdateWatchRoomRequest
{
    public string? DeviceId { get; set; }

    public string? DeviceName { get; set; }

    public string? ClientName { get; set; }

    public string? CustomLocationName { get; set; }

    public List<Guid> CompanionUserIds { get; set; } = new();
}

public sealed class DeviceLocationDto
{
    public string DeviceId { get; set; } = string.Empty;

    public string? DefaultDeviceName { get; set; }

    public string? CustomLocationName { get; set; }

    public string EffectiveLocation { get; set; } = string.Empty;

    public string? ClientName { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class RenameDeviceRequest
{
    public string? CustomLocationName { get; set; }
}

public sealed class AdminUserContactDto
{
    public UserSummaryDto User { get; set; } = new();

    public string? Email { get; set; }

    public bool NotifyEmail { get; set; } = true;

    public bool NotifyInApp { get; set; } = true;

    public bool NotifyExternal { get; set; } = true;
}

public sealed class UpdateAdminUserContactRequest
{
    public string? Email { get; set; }

    public bool NotifyEmail { get; set; } = true;
}
