using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Services;

public sealed class TmdbService
{
    public const string ImageBasePoster = "https://image.tmdb.org/t/p/w500";
    public const string ImageBaseBackdrop = "https://image.tmdb.org/t/p/w1280";
    public const string ImageBaseProfile = "https://image.tmdb.org/t/p/w185";

    private const string TmdbApiBase = "https://api.themoviedb.org/3";

    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILibraryManager _libraryManager;
    private readonly UserLookupHelper _userLookup;
    private readonly ILogger<TmdbService> _logger;

    public TmdbService(
        NitroPlaySocialDbFactory dbFactory,
        IHttpClientFactory httpClientFactory,
        ILibraryManager libraryManager,
        UserLookupHelper userLookup,
        ILogger<TmdbService> logger)
    {
        _dbFactory = dbFactory;
        _httpClientFactory = httpClientFactory;
        _libraryManager = libraryManager;
        _userLookup = userLookup;
        _logger = logger;
    }

    public static string NormalizeMediaType(string? mediaType)
    {
        if (string.Equals(mediaType, "tv", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "series", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "show", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "episode", StringComparison.OrdinalIgnoreCase))
        {
            return "tv";
        }

        return "movie";
    }

    public static string? BuildPosterUrl(string? posterPath)
    {
        if (string.IsNullOrWhiteSpace(posterPath))
        {
            return null;
        }

        if (posterPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || posterPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || posterPath.StartsWith("/Items/", StringComparison.Ordinal))
        {
            return posterPath;
        }

        return ImageBasePoster + (posterPath.StartsWith('/') ? posterPath : "/" + posterPath);
    }

    public static string? BuildBackdropUrl(string? backdropPath)
    {
        if (string.IsNullOrWhiteSpace(backdropPath))
        {
            return null;
        }

        if (backdropPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || backdropPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || backdropPath.StartsWith("/Items/", StringComparison.Ordinal))
        {
            return backdropPath;
        }

        return ImageBaseBackdrop + (backdropPath.StartsWith('/') ? backdropPath : "/" + backdropPath);
    }

    public async Task<DiscoverHomeDto> GetDiscoverHomeAsync(Guid currentUserId, CancellationToken ct)
    {
        var (apiKey, lang) = await GetTmdbCredentialsAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            // Fallback to local library items when TMDB API key is not configured yet
            return new DiscoverHomeDto
            {
                TmdbConfigured = false,
                PopularMovies = await GetLocalLibrarySummariesAsync(BaseItemKind.Movie, 20, currentUserId, ct).ConfigureAwait(false),
                PopularSeries = await GetLocalLibrarySummariesAsync(BaseItemKind.Series, 20, currentUserId, ct).ConfigureAwait(false),
            };
        }

        var trendingTask = FetchListAsync("/trending/all/week", apiKey, lang, null, ct);
        var popMoviesTask = FetchListAsync("/movie/popular", apiKey, lang, "movie", ct);
        var popSeriesTask = FetchListAsync("/tv/popular", apiKey, lang, "tv", ct);
        var upcomingTask = FetchListAsync("/movie/upcoming", apiKey, lang, "movie", ct);
        var topMoviesTask = FetchListAsync("/movie/top_rated", apiKey, lang, "movie", ct);
        var topSeriesTask = FetchListAsync("/tv/top_rated", apiKey, lang, "tv", ct);

        await Task.WhenAll(trendingTask, popMoviesTask, popSeriesTask, upcomingTask, topMoviesTask, topSeriesTask).ConfigureAwait(false);

        var trending = await EnrichSummariesAsync(await trendingTask.ConfigureAwait(false), currentUserId, ct).ConfigureAwait(false);
        var popMovies = await EnrichSummariesAsync(await popMoviesTask.ConfigureAwait(false), currentUserId, ct).ConfigureAwait(false);
        var popSeries = await EnrichSummariesAsync(await popSeriesTask.ConfigureAwait(false), currentUserId, ct).ConfigureAwait(false);
        var upcoming = await EnrichSummariesAsync(await upcomingTask.ConfigureAwait(false), currentUserId, ct).ConfigureAwait(false);
        var topMovies = await EnrichSummariesAsync(await topMoviesTask.ConfigureAwait(false), currentUserId, ct).ConfigureAwait(false);
        var topSeries = await EnrichSummariesAsync(await topSeriesTask.ConfigureAwait(false), currentUserId, ct).ConfigureAwait(false);

        return new DiscoverHomeDto
        {
            TmdbConfigured = true,
            Trending = trending,
            PopularMovies = popMovies,
            PopularSeries = popSeries,
            UpcomingMovies = upcoming,
            TopRatedMovies = topMovies,
            TopRatedSeries = topSeries,
        };
    }

    public async Task<List<MediaSummaryDto>> SearchAsync(string query, string? mediaTypeFilter, Guid currentUserId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new List<MediaSummaryDto>();
        }

        var (apiKey, lang) = await GetTmdbCredentialsAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return await SearchLocalLibraryAsync(query, currentUserId, ct).ConfigureAwait(false);
        }

        var endpoint = mediaTypeFilter?.ToLowerInvariant() switch
        {
            "movie" => $"/search/movie?query={Uri.EscapeDataString(query)}",
            "tv" => $"/search/tv?query={Uri.EscapeDataString(query)}",
            _ => $"/search/multi?query={Uri.EscapeDataString(query)}",
        };

        var forcedType = mediaTypeFilter?.ToLowerInvariant() is "movie" or "tv" ? mediaTypeFilter.ToLowerInvariant() : null;
        var items = await FetchListAsync(endpoint, apiKey, lang, forcedType, ct).ConfigureAwait(false);
        return await EnrichSummariesAsync(items, currentUserId, ct).ConfigureAwait(false);
    }

    public async Task<TmdbCacheEntity> EnsureCachedAsync(
        int tmdbId,
        string mediaType,
        string? fallbackTitle = null,
        string? fallbackPosterPath = null,
        int? fallbackYear = null,
        CancellationToken ct = default)
    {
        var normType = NormalizeMediaType(mediaType);
        await using var db = _dbFactory.CreateDbContext();
        var cached = await db.TmdbCache
            .FirstOrDefaultAsync(x => x.TmdbId == tmdbId && x.MediaType == normType, ct)
            .ConfigureAwait(false);

        if (cached is not null
            && cached.UpdatedAtUtc > DateTime.UtcNow.AddDays(-7)
            && !string.IsNullOrWhiteSpace(cached.MetadataJson)
            && cached.MetadataJson.Contains("\"recommendations\"", StringComparison.Ordinal)
            && cached.MetadataJson.Contains("\"videos\"", StringComparison.Ordinal))
        {
            return cached;
        }

        var (apiKey, lang) = await GetTmdbCredentialsAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(apiKey) && tmdbId > 0)
        {
            try
            {
                var path = normType == "tv"
                    ? $"/tv/{tmdbId}?append_to_response=credits,videos,recommendations,similar,content_ratings,external_ids,keywords&include_video_language=pt,en,null"
                    : $"/movie/{tmdbId}?append_to_response=credits,videos,recommendations,similar,release_dates,external_ids,keywords&include_video_language=pt,en,null";
                using var doc = await SendTmdbGetAsync(path, apiKey, lang, ct).ConfigureAwait(false);
                if (doc is not null)
                {
                    var root = doc.RootElement;
                    var entity = cached ?? new TmdbCacheEntity { TmdbId = tmdbId, MediaType = normType };
                    entity.Title = GetString(root, normType == "tv" ? "name" : "title") ?? fallbackTitle ?? $"TMDB #{tmdbId}";
                    entity.OriginalTitle = GetString(root, normType == "tv" ? "original_name" : "original_title");
                    entity.Overview = GetString(root, "overview");
                    entity.PosterPath = GetString(root, "poster_path") ?? fallbackPosterPath;
                    entity.BackdropPath = GetString(root, "backdrop_path");
                    entity.ReleaseYear = ParseYear(GetString(root, normType == "tv" ? "first_air_date" : "release_date")) ?? fallbackYear;
                    entity.VoteAverage = GetDouble(root, "vote_average");
                    entity.RuntimeMinutes = ExtractRuntime(root, normType);
                    entity.GenresJson = ExtractGenresJson(root);
                    entity.MetadataJson = root.GetRawText();
                    entity.UpdatedAtUtc = DateTime.UtcNow;

                    if (cached is null)
                    {
                        db.TmdbCache.Add(entity);
                    }

                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    return entity;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch TMDB details for {MediaType}/{TmdbId}", normType, tmdbId);
            }
        }

        // Fallback using local Jellyfin library item or caller fallback fields
        var localItem = FindLocalItemByTmdbId(tmdbId, normType);
        if (cached is not null)
        {
            return cached;
        }

        var fallback = new TmdbCacheEntity
        {
            TmdbId = tmdbId,
            MediaType = normType,
            Title = localItem?.Name ?? fallbackTitle ?? $"Título #{tmdbId}",
            OriginalTitle = localItem?.OriginalTitle,
            Overview = localItem?.Overview,
            PosterPath = fallbackPosterPath ?? (localItem is not null ? $"/Items/{localItem.Id:N}/Images/Primary" : null),
            BackdropPath = localItem is not null ? $"/Items/{localItem.Id:N}/Images/Backdrop/0" : null,
            ReleaseYear = localItem?.ProductionYear ?? fallbackYear,
            RuntimeMinutes = localItem?.RunTimeTicks.HasValue == true ? (int)(localItem.RunTimeTicks.Value / TimeSpan.TicksPerMinute) : null,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        db.TmdbCache.Add(fallback);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return fallback;
    }

    public async Task<CatalogDetailDto?> GetDetailAsync(int tmdbId, string mediaType, Guid currentUserId, CancellationToken ct)
    {
        var normType = NormalizeMediaType(mediaType);
        var cached = await EnsureCachedAsync(tmdbId, normType, ct: ct).ConfigureAwait(false);
        var summary = ToSummary(cached);
        var enriched = (await EnrichSummariesAsync(new List<MediaSummaryDto> { summary }, currentUserId, ct).ConfigureAwait(false)).First();

        var detail = new CatalogDetailDto
        {
            Media = enriched,
        };

        var rawRecommendations = new List<MediaSummaryDto>();
        var rawSimilar = new List<MediaSummaryDto>();

        if (!string.IsNullOrWhiteSpace(cached.MetadataJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(cached.MetadataJson);
                var root = doc.RootElement;
                detail.Tagline = GetString(root, "tagline");
                detail.Status = GetString(root, "status");
                detail.ReleaseDate = GetString(root, normType == "tv" ? "first_air_date" : "release_date");
                detail.OriginalLanguage = GetString(root, "original_language");
                detail.Budget = GetLong(root, "budget") is > 0 and var budgetVal ? budgetVal : null;
                detail.Revenue = GetLong(root, "revenue") is > 0 and var revenueVal ? revenueVal : null;
                detail.VoteCount = GetInt(root, "vote_count");
                detail.NumberOfSeasons = GetInt(root, "number_of_seasons");
                detail.NumberOfEpisodes = GetInt(root, "number_of_episodes");
                detail.Certification = ExtractCertification(root, normType);

                if (root.TryGetProperty("external_ids", out var extIds) && extIds.ValueKind == JsonValueKind.Object)
                {
                    detail.ImdbId = GetString(extIds, "imdb_id");
                }
                else
                {
                    detail.ImdbId = GetString(root, "imdb_id");
                }

                if (normType == "tv" && root.TryGetProperty("created_by", out var creatorsArr) && creatorsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var cr in creatorsArr.EnumerateArray())
                    {
                        var cname = GetString(cr, "name");
                        if (!string.IsNullOrWhiteSpace(cname) && !detail.Directors.Contains(cname, StringComparer.OrdinalIgnoreCase))
                        {
                            detail.Directors.Add(cname);
                        }
                    }
                }

                if (root.TryGetProperty("credits", out var credits) && credits.ValueKind == JsonValueKind.Object)
                {
                    if (credits.TryGetProperty("cast", out var castArr) && castArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in castArr.EnumerateArray().Take(18))
                        {
                            var profile = GetString(c, "profile_path");
                            detail.Cast.Add(new CastMemberDto
                            {
                                Id = GetInt(c, "id") ?? 0,
                                Name = GetString(c, "name") ?? string.Empty,
                                Character = GetString(c, "character"),
                                ProfileUrl = string.IsNullOrWhiteSpace(profile) ? null : ImageBaseProfile + profile,
                            });
                        }
                    }

                    if (credits.TryGetProperty("crew", out var crewArr) && crewArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var cr in crewArr.EnumerateArray())
                        {
                            var name = GetString(cr, "name");
                            var job = GetString(cr, "job");
                            var dept = GetString(cr, "department");
                            if (string.IsNullOrWhiteSpace(name))
                            {
                                continue;
                            }

                            if (string.Equals(job, "Director", StringComparison.OrdinalIgnoreCase)
                                && !detail.Directors.Contains(name, StringComparer.OrdinalIgnoreCase))
                            {
                                detail.Directors.Add(name);
                            }
                            else if ((string.Equals(dept, "Writing", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(job, "Screenplay", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(job, "Writer", StringComparison.OrdinalIgnoreCase))
                                && detail.Writers.Count < 4
                                && !detail.Writers.Contains(name, StringComparer.OrdinalIgnoreCase))
                            {
                                detail.Writers.Add(name);
                            }
                        }
                    }
                }

                if (normType == "tv" && root.TryGetProperty("networks", out var networksArr) && networksArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var n in networksArr.EnumerateArray())
                    {
                        var nName = GetString(n, "name");
                        if (!string.IsNullOrWhiteSpace(nName) && !detail.Studios.Contains(nName, StringComparer.OrdinalIgnoreCase))
                        {
                            detail.Studios.Add(nName);
                        }
                    }
                }

                if (root.TryGetProperty("production_companies", out var compArr) && compArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var co in compArr.EnumerateArray().Take(6))
                    {
                        var coName = GetString(co, "name");
                        if (!string.IsNullOrWhiteSpace(coName) && !detail.Studios.Contains(coName, StringComparer.OrdinalIgnoreCase))
                        {
                            detail.Studios.Add(coName);
                        }
                    }
                }

                if (root.TryGetProperty("production_countries", out var countryArr) && countryArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var co in countryArr.EnumerateArray())
                    {
                        var coName = GetString(co, "name");
                        if (!string.IsNullOrWhiteSpace(coName) && !detail.Countries.Contains(coName, StringComparer.OrdinalIgnoreCase))
                        {
                            detail.Countries.Add(coName);
                        }
                    }
                }

                if (root.TryGetProperty("keywords", out var kwNode) && kwNode.ValueKind == JsonValueKind.Object)
                {
                    var kwProp = normType == "tv" ? "results" : "keywords";
                    if (kwNode.TryGetProperty(kwProp, out var kwArr) && kwArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var kw in kwArr.EnumerateArray().Take(10))
                        {
                            var kwName = GetString(kw, "name");
                            if (!string.IsNullOrWhiteSpace(kwName))
                            {
                                detail.Keywords.Add(kwName);
                            }
                        }
                    }
                }

                if (root.TryGetProperty("videos", out var videosNode)
                    && videosNode.TryGetProperty("results", out var videosArr)
                    && videosArr.ValueKind == JsonValueKind.Array)
                {
                    var candidates = new List<(int Priority, MediaVideoDto Video)>();
                    foreach (var v in videosArr.EnumerateArray())
                    {
                        var site = GetString(v, "site");
                        var key = GetString(v, "key");
                        var type = GetString(v, "type") ?? string.Empty;
                        var name = GetString(v, "name") ?? type;
                        if (!string.Equals(site, "YouTube", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(key))
                        {
                            continue;
                        }

                        var isOfficial = v.TryGetProperty("official", out var offEl) && offEl.ValueKind == JsonValueKind.True;
                        var langCode = GetString(v, "iso_639_1") ?? string.Empty;
                        var priority = 100;
                        if (string.Equals(type, "Trailer", StringComparison.OrdinalIgnoreCase))
                        {
                            priority -= 40;
                        }
                        else if (string.Equals(type, "Teaser", StringComparison.OrdinalIgnoreCase))
                        {
                            priority -= 20;
                        }

                        if (isOfficial)
                        {
                            priority -= 15;
                        }

                        if (string.Equals(langCode, "pt", StringComparison.OrdinalIgnoreCase))
                        {
                            priority -= 10;
                        }

                        candidates.Add((priority, new MediaVideoDto
                        {
                            Key = key,
                            Name = name,
                            Site = "YouTube",
                            Type = type,
                            Url = $"https://www.youtube.com/watch?v={key}",
                        }));
                    }

                    detail.Trailers.AddRange(candidates
                        .OrderBy(c => c.Priority)
                        .Select(c => c.Video)
                        .GroupBy(v => v.Key, StringComparer.Ordinal)
                        .Select(g => g.First())
                        .Take(6));
                }

                if (root.TryGetProperty("seasons", out var seasonsArr) && seasonsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in seasonsArr.EnumerateArray())
                    {
                        var sNum = GetInt(s, "season_number") ?? 0;
                        if (sNum <= 0)
                        {
                            continue;
                        }

                        detail.Seasons.Add(new SeasonSummaryDto
                        {
                            SeasonNumber = sNum,
                            Name = GetString(s, "name") ?? $"Temporada {sNum}",
                            Overview = GetString(s, "overview"),
                            EpisodeCount = GetInt(s, "episode_count") ?? 0,
                            PosterUrl = BuildPosterUrl(GetString(s, "poster_path")),
                            AirDate = GetString(s, "air_date"),
                        });
                    }
                }

                rawRecommendations = ParseNestedSummaryList(root, "recommendations", normType, 14);
                rawSimilar = ParseNestedSummaryList(root, "similar", normType, 14);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not parse cached TMDB MetadataJson for {MediaType}/{TmdbId}", normType, tmdbId);
            }
        }

        var combinedRelated = rawRecommendations.Concat(rawSimilar).ToList();
        if (combinedRelated.Count > 0)
        {
            await EnrichSummariesAsync(combinedRelated, currentUserId, ct).ConfigureAwait(false);
            detail.Recommendations = rawRecommendations;
            detail.Similar = rawSimilar;
        }

        await using var db = _dbFactory.CreateDbContext();
        detail.InMyWatchlist = await db.WatchlistItems
            .AnyAsync(x => x.UserId == currentUserId && x.TmdbId == tmdbId && x.MediaType == normType, ct)
            .ConfigureAwait(false);

        var sessions = await db.WatchSessions
            .Include(x => x.Participants)
            .Where(x => x.TmdbId == tmdbId && x.MediaType == normType)
            .OrderByDescending(x => x.WatchedAtUtc)
            .Take(50)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var mySessions = sessions.Where(s => s.Participants.Any(p => p.UserId.Equals(currentUserId))).ToList();
        detail.MyWatchCount = mySessions.Count;
        detail.MyLatestRating = mySessions
            .SelectMany(s => s.Participants.Where(p => p.UserId.Equals(currentUserId) && p.Rating.HasValue))
            .Select(p => p.Rating)
            .FirstOrDefault();

        // Latest rating per friend
        var latestByUser = new Dictionary<Guid, FriendRatingSummaryDto>();
        foreach (var s in sessions)
        {
            detail.FriendsSessions.Add(new WatchSessionDto
            {
                Id = s.Id,
                Creator = _userLookup.GetSummary(s.CreatorUserId),
                Media = enriched,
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
            });

            foreach (var p in s.Participants)
            {
                if (!latestByUser.ContainsKey(p.UserId))
                {
                    latestByUser[p.UserId] = new FriendRatingSummaryDto
                    {
                        User = _userLookup.GetSummary(p.UserId),
                        Rating = p.Rating,
                        ReviewText = p.ReviewText,
                        HasSpoiler = p.HasSpoiler,
                        Liked = p.Liked,
                        WatchedAtUtc = s.WatchedAtUtc,
                        Location = s.Location,
                        SessionId = s.Id,
                    };
                }
            }
        }

        detail.FriendsRatings = latestByUser.Values.ToList();
        return detail;
    }

    public async Task<CatalogDetailDto?> GetDetailByJellyfinItemAsync(Guid itemId, Guid currentUserId, CancellationToken ct)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is null)
        {
            return null;
        }

        var resolved = ResolveTmdbIdentity(item);
        if (resolved is null)
        {
            return null;
        }

        var (tmdbId, mediaType) = resolved.Value;
        await EnsureCachedAsync(
            tmdbId,
            mediaType,
            fallbackTitle: item is Episode ep ? ep.Series?.Name ?? ep.Name : item.Name,
            fallbackPosterPath: $"/Items/{(item is Episode e && !e.SeriesId.Equals(Guid.Empty) ? e.SeriesId : item.Id):N}/Images/Primary",
            fallbackYear: item.ProductionYear,
            ct: ct).ConfigureAwait(false);

        return await GetDetailAsync(tmdbId, mediaType, currentUserId, ct).ConfigureAwait(false);
    }

    public (int TmdbId, string MediaType)? ResolveTmdbIdentity(BaseItem item)
    {
        if (item is Episode episode)
        {
            var series = episode.Series ?? (!episode.SeriesId.Equals(Guid.Empty) ? _libraryManager.GetItemById(episode.SeriesId) as Series : null);
            if (series is not null && TryGetTmdbId(series, out var seriesTmdb))
            {
                return (seriesTmdb, "tv");
            }
        }

        if (item is Series && TryGetTmdbId(item, out var tvTmdb))
        {
            return (tvTmdb, "tv");
        }

        if (item is Movie && TryGetTmdbId(item, out var movieTmdb))
        {
            return (movieTmdb, "movie");
        }

        if (TryGetTmdbId(item, out var genericTmdb))
        {
            var type = item.GetBaseItemKind() == BaseItemKind.Series || item.GetBaseItemKind() == BaseItemKind.Episode ? "tv" : "movie";
            return (genericTmdb, type);
        }

        return null;
    }

    public BaseItem? FindLocalItemByTmdbId(int tmdbId, string mediaType)
    {
        if (tmdbId <= 0)
        {
            return null;
        }

        var normType = NormalizeMediaType(mediaType);
        var kind = normType == "tv" ? BaseItemKind.Series : BaseItemKind.Movie;
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { kind },
            HasAnyProviderId = new Dictionary<string, string>
            {
                [MetadataProvider.Tmdb.ToString()] = tmdbId.ToString(CultureInfo.InvariantCulture),
            },
            Limit = 1,
        });
        return items.FirstOrDefault();
    }

    public async Task<List<MediaSummaryDto>> EnrichSummariesAsync(List<MediaSummaryDto> summaries, Guid currentUserId, CancellationToken ct)
    {
        if (summaries.Count == 0)
        {
            return summaries;
        }

        var movieIds = summaries.Where(s => s.MediaType == "movie" && s.TmdbId > 0).Select(s => s.TmdbId.ToString(CultureInfo.InvariantCulture)).Distinct().ToArray();
        var tvIds = summaries.Where(s => s.MediaType == "tv" && s.TmdbId > 0).Select(s => s.TmdbId.ToString(CultureInfo.InvariantCulture)).Distinct().ToArray();

        var localMap = new Dictionary<(int TmdbId, string MediaType), Guid>();
        if (movieIds.Length > 0)
        {
            var movies = _libraryManager.GetItemList(new InternalItemsQuery
            {
                Recursive = true,
                IncludeItemTypes = new[] { BaseItemKind.Movie },
                HasAnyProviderIds = new Dictionary<string, string[]> { [MetadataProvider.Tmdb.ToString()] = movieIds },
            });
            foreach (var m in movies)
            {
                if (TryGetTmdbId(m, out var tid))
                {
                    localMap[(tid, "movie")] = m.Id;
                }
            }
        }

        if (tvIds.Length > 0)
        {
            var series = _libraryManager.GetItemList(new InternalItemsQuery
            {
                Recursive = true,
                IncludeItemTypes = new[] { BaseItemKind.Series },
                HasAnyProviderIds = new Dictionary<string, string[]> { [MetadataProvider.Tmdb.ToString()] = tvIds },
            });
            foreach (var s in series)
            {
                if (TryGetTmdbId(s, out var tid))
                {
                    localMap[(tid, "tv")] = s.Id;
                }
            }
        }

        var allTmdbIds = summaries.Select(s => s.TmdbId).Distinct().ToList();
        await using var db = _dbFactory.CreateDbContext();

        var sessions = await db.WatchSessions
            .Include(s => s.Participants)
            .Where(s => allTmdbIds.Contains(s.TmdbId))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var requests = await db.MediaRequests
            .Include(r => r.Votes)
            .Where(r => allTmdbIds.Contains(r.TmdbId) && r.Status != "declined")
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (var item in summaries)
        {
            if (localMap.TryGetValue((item.TmdbId, item.MediaType), out var jfId))
            {
                item.IsAvailableInLibrary = true;
                item.JellyfinItemId = jfId;
            }

            var matchingParticipants = sessions
                .Where(s => s.TmdbId == item.TmdbId && s.MediaType == item.MediaType)
                .SelectMany(s => s.Participants)
                .ToList();

            var distinctWatchers = matchingParticipants.Select(p => p.UserId).Distinct().Count();
            item.FriendsWatchedCount = distinctWatchers;

            var latestRatingsPerUser = matchingParticipants
                .Where(p => p.Rating.HasValue)
                .GroupBy(p => p.UserId)
                .Select(g => g.OrderByDescending(p => p.RatedAtUtc).First().Rating!.Value)
                .ToList();

            if (latestRatingsPerUser.Count > 0)
            {
                item.FriendsAverageRating = Math.Round(latestRatingsPerUser.Average(), 2);
            }

            var req = requests.FirstOrDefault(r => r.TmdbId == item.TmdbId && r.MediaType == item.MediaType);
            if (req is not null)
            {
                item.ActiveRequest = new MediaRequestDto
                {
                    Id = req.Id,
                    RequestedBy = _userLookup.GetSummary(req.RequestedByUserId),
                    Note = req.Note,
                    Status = req.Status,
                    AdminNote = req.AdminNote,
                    FulfilledJellyfinItemId = req.FulfilledJellyfinItemId,
                    VoteCount = req.Votes.Count,
                    HasMyVote = req.Votes.Any(v => v.UserId.Equals(currentUserId)),
                    CreatedAtUtc = req.CreatedAtUtc,
                    UpdatedAtUtc = req.UpdatedAtUtc,
                };
            }
        }

        return summaries;
    }

    public static MediaSummaryDto ToSummary(TmdbCacheEntity entity)
    {
        var genres = new List<string>();
        if (!string.IsNullOrWhiteSpace(entity.GenresJson))
        {
            try
            {
                genres = JsonSerializer.Deserialize<List<string>>(entity.GenresJson) ?? new List<string>();
            }
            catch
            {
                // ignore malformed genre json
            }
        }

        return new MediaSummaryDto
        {
            TmdbId = entity.TmdbId,
            MediaType = entity.MediaType,
            Title = entity.Title,
            OriginalTitle = entity.OriginalTitle,
            Overview = entity.Overview,
            PosterUrl = BuildPosterUrl(entity.PosterPath),
            BackdropUrl = BuildBackdropUrl(entity.BackdropPath),
            ReleaseYear = entity.ReleaseYear,
            RuntimeMinutes = entity.RuntimeMinutes,
            TmdbRating = entity.VoteAverage.HasValue ? Math.Round(entity.VoteAverage.Value, 1) : null,
            Genres = genres,
        };
    }

    private async Task<List<MediaSummaryDto>> GetLocalLibrarySummariesAsync(BaseItemKind kind, int limit, Guid currentUserId, CancellationToken ct)
    {
        var mediaType = kind == BaseItemKind.Series ? "tv" : "movie";
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { kind },
            Limit = limit,
        });

        var list = new List<MediaSummaryDto>();
        foreach (var item in items)
        {
            if (!TryGetTmdbId(item, out var tmdbId))
            {
                continue;
            }

            list.Add(new MediaSummaryDto
            {
                TmdbId = tmdbId,
                MediaType = mediaType,
                Title = item.Name,
                OriginalTitle = item.OriginalTitle,
                Overview = item.Overview,
                PosterUrl = $"/Items/{item.Id:N}/Images/Primary",
                BackdropUrl = $"/Items/{item.Id:N}/Images/Backdrop/0",
                ReleaseYear = item.ProductionYear,
                IsAvailableInLibrary = true,
                JellyfinItemId = item.Id,
            });
        }

        return await EnrichSummariesAsync(list, currentUserId, ct).ConfigureAwait(false);
    }

    private async Task<List<MediaSummaryDto>> SearchLocalLibraryAsync(string query, Guid currentUserId, CancellationToken ct)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
            SearchTerm = query,
            Limit = 25,
        });

        var list = new List<MediaSummaryDto>();
        foreach (var item in items)
        {
            if (!TryGetTmdbId(item, out var tmdbId))
            {
                continue;
            }

            var mediaType = item is Series ? "tv" : "movie";
            list.Add(new MediaSummaryDto
            {
                TmdbId = tmdbId,
                MediaType = mediaType,
                Title = item.Name,
                OriginalTitle = item.OriginalTitle,
                Overview = item.Overview,
                PosterUrl = $"/Items/{item.Id:N}/Images/Primary",
                BackdropUrl = $"/Items/{item.Id:N}/Images/Backdrop/0",
                ReleaseYear = item.ProductionYear,
                IsAvailableInLibrary = true,
                JellyfinItemId = item.Id,
            });
        }

        return await EnrichSummariesAsync(list, currentUserId, ct).ConfigureAwait(false);
    }

    private async Task<List<MediaSummaryDto>> FetchListAsync(string endpoint, string apiKey, string lang, string? forcedMediaType, CancellationToken ct)
    {
        var results = new List<MediaSummaryDto>();
        using var doc = await SendTmdbGetAsync(endpoint, apiKey, lang, ct).ConfigureAwait(false);
        if (doc is null || !doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        foreach (var el in arr.EnumerateArray())
        {
            var rawType = forcedMediaType ?? GetString(el, "media_type");
            if (rawType is not ("movie" or "tv"))
            {
                continue;
            }

            var id = GetInt(el, "id") ?? 0;
            if (id <= 0)
            {
                continue;
            }

            var title = GetString(el, rawType == "tv" ? "name" : "title") ?? string.Empty;
            var origTitle = GetString(el, rawType == "tv" ? "original_name" : "original_title");
            var poster = GetString(el, "poster_path");
            var backdrop = GetString(el, "backdrop_path");
            var date = GetString(el, rawType == "tv" ? "first_air_date" : "release_date");
            var vote = GetDouble(el, "vote_average");

            results.Add(new MediaSummaryDto
            {
                TmdbId = id,
                MediaType = rawType,
                Title = title,
                OriginalTitle = origTitle,
                Overview = GetString(el, "overview"),
                PosterUrl = BuildPosterUrl(poster),
                BackdropUrl = BuildBackdropUrl(backdrop),
                ReleaseYear = ParseYear(date),
                TmdbRating = vote.HasValue ? Math.Round(vote.Value, 1) : null,
            });
        }

        return results;
    }

    private async Task<JsonDocument?> SendTmdbGetAsync(string pathAndQuery, string apiKey, string lang, CancellationToken ct)
    {
        var sep = pathAndQuery.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var isBearer = apiKey.Length > 60 || apiKey.StartsWith("eyJ", StringComparison.Ordinal);
        var url = isBearer
            ? $"{TmdbApiBase}{pathAndQuery}{sep}language={Uri.EscapeDataString(lang)}"
            : $"{TmdbApiBase}{pathAndQuery}{sep}api_key={Uri.EscapeDataString(apiKey)}&language={Uri.EscapeDataString(lang)}";

        var client = _httpClientFactory.CreateClient("NitroPlayTmdb");
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (isBearer)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("TMDB request failed ({StatusCode}) for {Path}", (int)resp.StatusCode, pathAndQuery);
            return null;
        }

        var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task<(string? ApiKey, string Language)> GetTmdbCredentialsAsync(CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var settings = await db.AdminSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct).ConfigureAwait(false);
        var key = !string.IsNullOrWhiteSpace(settings?.TmdbApiKey)
            ? settings.TmdbApiKey.Trim()
            : Environment.GetEnvironmentVariable("NITROPLAY_TMDB_API_KEY");
        var lang = string.IsNullOrWhiteSpace(settings?.TmdbLanguage) ? "pt-BR" : settings.TmdbLanguage;
        return (key, lang);
    }

    private static bool TryGetTmdbId(BaseItem item, out int tmdbId)
    {
        tmdbId = 0;
        if (item.ProviderIds is not null
            && item.ProviderIds.TryGetValue(MetadataProvider.Tmdb.ToString(), out var raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            tmdbId = parsed;
            return true;
        }

        return false;
    }

    private static string? GetString(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? GetInt(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static long? GetLong(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

    private static double? GetDouble(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;

    private static string? ExtractCertification(JsonElement root, string mediaType)
    {
        if (mediaType == "tv")
        {
            if (root.TryGetProperty("content_ratings", out var crNode)
                && crNode.TryGetProperty("results", out var crArr)
                && crArr.ValueKind == JsonValueKind.Array)
            {
                string? usRating = null;
                foreach (var entry in crArr.EnumerateArray())
                {
                    var iso = GetString(entry, "iso_3166_1");
                    var rating = GetString(entry, "rating");
                    if (string.IsNullOrWhiteSpace(rating))
                    {
                        continue;
                    }

                    if (string.Equals(iso, "BR", StringComparison.OrdinalIgnoreCase))
                    {
                        return rating;
                    }

                    if (string.Equals(iso, "US", StringComparison.OrdinalIgnoreCase))
                    {
                        usRating = rating;
                    }
                }

                return usRating;
            }

            return null;
        }

        if (root.TryGetProperty("release_dates", out var rdNode)
            && rdNode.TryGetProperty("results", out var rdArr)
            && rdArr.ValueKind == JsonValueKind.Array)
        {
            string? usCert = null;
            foreach (var entry in rdArr.EnumerateArray())
            {
                var iso = GetString(entry, "iso_3166_1");
                if (!entry.TryGetProperty("release_dates", out var dates) || dates.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string? cert = null;
                foreach (var d in dates.EnumerateArray())
                {
                    var c = GetString(d, "certification");
                    if (!string.IsNullOrWhiteSpace(c))
                    {
                        cert = c;
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(cert))
                {
                    continue;
                }

                if (string.Equals(iso, "BR", StringComparison.OrdinalIgnoreCase))
                {
                    return cert;
                }

                if (string.Equals(iso, "US", StringComparison.OrdinalIgnoreCase))
                {
                    usCert = cert;
                }
            }

            return usCert;
        }

        return null;
    }

    private static List<MediaSummaryDto> ParseNestedSummaryList(JsonElement root, string propertyName, string fallbackMediaType, int limit)
    {
        var list = new List<MediaSummaryDto>();
        if (!root.TryGetProperty(propertyName, out var node)
            || !node.TryGetProperty("results", out var arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var el in arr.EnumerateArray())
        {
            if (list.Count >= limit)
            {
                break;
            }

            var rawType = GetString(el, "media_type") ?? fallbackMediaType;
            if (rawType is not ("movie" or "tv"))
            {
                continue;
            }

            var id = GetInt(el, "id") ?? 0;
            if (id <= 0)
            {
                continue;
            }

            var title = GetString(el, rawType == "tv" ? "name" : "title") ?? string.Empty;
            var origTitle = GetString(el, rawType == "tv" ? "original_name" : "original_title");
            var poster = GetString(el, "poster_path");
            var backdrop = GetString(el, "backdrop_path");
            var date = GetString(el, rawType == "tv" ? "first_air_date" : "release_date");
            var vote = GetDouble(el, "vote_average");

            list.Add(new MediaSummaryDto
            {
                TmdbId = id,
                MediaType = rawType,
                Title = title,
                OriginalTitle = origTitle,
                Overview = GetString(el, "overview"),
                PosterUrl = BuildPosterUrl(poster),
                BackdropUrl = BuildBackdropUrl(backdrop),
                ReleaseYear = ParseYear(date),
                TmdbRating = vote.HasValue ? Math.Round(vote.Value, 1) : null,
            });
        }

        return list;
    }

    private static int? ParseYear(string? dateStr)
        => !string.IsNullOrWhiteSpace(dateStr) && dateStr.Length >= 4 && int.TryParse(dateStr.AsSpan(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ? y : null;

    private static int? ExtractRuntime(JsonElement root, string mediaType)
    {
        if (mediaType == "movie")
        {
            return GetInt(root, "runtime");
        }

        if (root.TryGetProperty("episode_run_time", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var rt) && rt > 0)
                {
                    return rt;
                }
            }
        }

        return null;
    }

    private static string? ExtractGenresJson(JsonElement root)
    {
        if (!root.TryGetProperty("genres", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var names = new List<string>();
        foreach (var g in arr.EnumerateArray())
        {
            var name = GetString(g, "name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        return JsonSerializer.Serialize(names);
    }
}
