using Microsoft.EntityFrameworkCore;

namespace NitroPlay.Social.Data;

public sealed class NitroPlaySocialDbContext : DbContext
{
    public NitroPlaySocialDbContext(DbContextOptions<NitroPlaySocialDbContext> options)
        : base(options)
    {
    }

    public DbSet<TmdbCacheEntity> TmdbCache => Set<TmdbCacheEntity>();

    public DbSet<WatchSessionEntity> WatchSessions => Set<WatchSessionEntity>();

    public DbSet<WatchSessionParticipantEntity> WatchSessionParticipants => Set<WatchSessionParticipantEntity>();

    public DbSet<PendingWatchPromptEntity> PendingWatchPrompts => Set<PendingWatchPromptEntity>();

    public DbSet<WatchlistItemEntity> WatchlistItems => Set<WatchlistItemEntity>();

    public DbSet<CustomListEntity> CustomLists => Set<CustomListEntity>();

    public DbSet<CustomListItemEntity> CustomListItems => Set<CustomListItemEntity>();

    public DbSet<MediaRequestEntity> MediaRequests => Set<MediaRequestEntity>();

    public DbSet<MediaRequestVoteEntity> MediaRequestVotes => Set<MediaRequestVoteEntity>();

    public DbSet<ActivityEventEntity> ActivityEvents => Set<ActivityEventEntity>();

    public DbSet<ActivityReactionEntity> ActivityReactions => Set<ActivityReactionEntity>();

    public DbSet<ActivityCommentEntity> ActivityComments => Set<ActivityCommentEntity>();

    public DbSet<NotificationEntity> Notifications => Set<NotificationEntity>();

    public DbSet<UserNotificationPrefsEntity> UserNotificationPrefs => Set<UserNotificationPrefsEntity>();

    public DbSet<SocialAdminSettingsEntity> AdminSettings => Set<SocialAdminSettingsEntity>();

    public DbSet<DeviceLocationEntity> DeviceLocations => Set<DeviceLocationEntity>();

    public DbSet<ActiveWatchRoomEntity> ActiveWatchRooms => Set<ActiveWatchRoomEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TmdbCacheEntity>(e =>
        {
            e.HasKey(x => new { x.TmdbId, x.MediaType });
        });

        modelBuilder.Entity<WatchSessionEntity>(e =>
        {
            e.HasIndex(x => x.WatchedAtUtc);
            e.HasIndex(x => new { x.TmdbId, x.MediaType });
            e.HasIndex(x => x.CreatorUserId);
            e.HasMany(x => x.Participants)
                .WithOne(p => p.Session)
                .HasForeignKey(p => p.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WatchSessionParticipantEntity>(e =>
        {
            e.HasKey(x => new { x.SessionId, x.UserId });
            e.HasIndex(x => x.UserId);
        });

        modelBuilder.Entity<PendingWatchPromptEntity>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.IsDismissed, x.FinishedAtUtc });
        });

        modelBuilder.Entity<WatchlistItemEntity>(e =>
        {
            e.HasKey(x => new { x.UserId, x.TmdbId, x.MediaType });
            e.HasIndex(x => x.AddedAtUtc);
        });

        modelBuilder.Entity<CustomListEntity>(e =>
        {
            e.HasIndex(x => x.OwnerUserId);
            e.HasMany(x => x.Items)
                .WithOne(i => i.List)
                .HasForeignKey(i => i.ListId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomListItemEntity>(e =>
        {
            e.HasIndex(x => new { x.ListId, x.TmdbId, x.MediaType }).IsUnique();
        });

        modelBuilder.Entity<MediaRequestEntity>(e =>
        {
            e.HasIndex(x => new { x.TmdbId, x.MediaType });
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasMany(x => x.Votes)
                .WithOne(v => v.Request)
                .HasForeignKey(v => v.RequestId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaRequestVoteEntity>(e =>
        {
            e.HasKey(x => new { x.RequestId, x.UserId });
        });

        modelBuilder.Entity<ActivityEventEntity>(e =>
        {
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasIndex(x => x.ActorUserId);
            e.HasMany(x => x.Reactions)
                .WithOne(r => r.Event)
                .HasForeignKey(r => r.EventId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Comments)
                .WithOne(c => c.Event)
                .HasForeignKey(c => c.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ActivityReactionEntity>(e =>
        {
            e.HasKey(x => new { x.EventId, x.UserId });
        });

        modelBuilder.Entity<ActivityCommentEntity>(e =>
        {
            e.HasIndex(x => new { x.EventId, x.CreatedAtUtc });
        });

        modelBuilder.Entity<NotificationEntity>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAtUtc });
        });

        modelBuilder.Entity<DeviceLocationEntity>(e =>
        {
            e.HasKey(x => x.DeviceId);
            e.HasIndex(x => x.UpdatedAtUtc);
        });

        modelBuilder.Entity<ActiveWatchRoomEntity>(e =>
        {
            e.HasKey(x => new { x.UserId, x.DeviceId });
            e.HasIndex(x => x.ExpiresAtUtc);
        });
    }
}
