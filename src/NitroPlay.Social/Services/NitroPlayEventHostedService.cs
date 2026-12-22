using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NitroPlay.Social.Data;

namespace NitroPlay.Social.Services;

public sealed class NitroPlayEventHostedService : IHostedService
{
    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly ISessionManager _sessionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly TmdbService _tmdbService;
    private readonly ActiveWatchRoomService _watchRoomService;
    private readonly WatchSessionService _sessionService;
    private readonly MediaRequestService _requestService;
    private readonly ILogger<NitroPlayEventHostedService> _logger;

    public NitroPlayEventHostedService(
        NitroPlaySocialDbFactory dbFactory,
        ISessionManager sessionManager,
        ILibraryManager libraryManager,
        TmdbService tmdbService,
        ActiveWatchRoomService watchRoomService,
        WatchSessionService sessionService,
        MediaRequestService requestService,
        ILogger<NitroPlayEventHostedService> logger)
    {
        _dbFactory = dbFactory;
        _sessionManager = sessionManager;
        _libraryManager = libraryManager;
        _tmdbService = tmdbService;
        _watchRoomService = watchRoomService;
        _sessionService = sessionService;
        _requestService = requestService;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _dbFactory.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        _libraryManager.ItemAdded += OnItemAdded;
        _libraryManager.ItemUpdated += OnItemAdded;
        _logger.LogInformation("NitroPlay Social event listeners started.");
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        _libraryManager.ItemAdded -= OnItemAdded;
        _libraryManager.ItemUpdated -= OnItemAdded;
        return Task.CompletedTask;
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        if (e.Item is null || e.Users is null || e.Users.Count == 0)
        {
            return;
        }

        // Only prompt for movies or episodes when >= 85% watched (or PlayedToCompletion)
        var isCompleted = e.PlayedToCompletion;
        if (!isCompleted && e.PlaybackPositionTicks.HasValue && e.Item.RunTimeTicks.HasValue && e.Item.RunTimeTicks.Value > 0)
        {
            var ratio = (double)e.PlaybackPositionTicks.Value / e.Item.RunTimeTicks.Value;
            isCompleted = ratio >= 0.85;
        }

        if (!isCompleted)
        {
            return;
        }

        var resolved = _tmdbService.ResolveTmdbIdentity(e.Item);
        if (resolved is null)
        {
            return;
        }

        var (tmdbId, mediaType) = resolved.Value;
        var isEpisode = e.Item is Episode;
        var episode = e.Item as Episode;
        var displayTitle = isEpisode
            ? $"{episode?.Series?.Name ?? e.Item.Name} · T{episode?.ParentIndexNumber ?? 0}E{episode?.IndexNumber ?? 0}"
            : e.Item.Name;
        var posterItemId = isEpisode && episode is not null && !episode.SeriesId.Equals(Guid.Empty)
            ? episode.SeriesId
            : e.Item.Id;
        var posterPath = $"/Items/{posterItemId:N}/Images/Primary";

        var deviceId = e.DeviceId ?? e.Session?.DeviceId;
        var deviceName = e.DeviceName ?? e.Session?.DeviceName;
        var clientName = e.ClientName ?? e.Session?.Client;

        foreach (var user in e.Users)
        {
            var uid = user.Id;
            _ = Task.Run(async () =>
            {
                try
                {
                    var (companions, locationLabel) = await _watchRoomService
                        .ResolveForPlaybackAsync(uid, deviceId, deviceName, clientName, CancellationToken.None)
                        .ConfigureAwait(false);

                    await _sessionService.AutoRecordFromPlaybackAsync(
                        uid,
                        tmdbId,
                        mediaType,
                        displayTitle,
                        isEpisode ? episode?.Series?.Name : e.Item.Name,
                        posterPath,
                        e.Item.ProductionYear,
                        e.Item.Id,
                        episode?.ParentIndexNumber,
                        episode?.IndexNumber,
                        isEpisode ? e.Item.Name : null,
                        companions,
                        locationLabel,
                        CancellationToken.None).ConfigureAwait(false);

                    _logger.LogInformation(
                        "Auto-recorded NitroPlay watch session for user {UserId} on {Title} at {Location} with {CompanionCount} companion(s).",
                        uid,
                        displayTitle,
                        locationLabel,
                        companions.Count);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error auto-recording watch session for user {UserId}", uid);
                }
            });
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is not (Movie or Series))
        {
            return;
        }

        var resolved = _tmdbService.ResolveTmdbIdentity(e.Item);
        if (resolved is null)
        {
            return;
        }

        var (tmdbId, mediaType) = resolved.Value;
        var itemId = e.Item.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await _requestService.TryAutoFulfillByTmdbAsync(tmdbId, mediaType, itemId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error checking auto-fulfill for {MediaType}/{TmdbId}", mediaType, tmdbId);
            }
        });
    }
}
