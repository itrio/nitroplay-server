using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api;
using Jellyfin.Api.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Controllers;

[Route("NitroPlay")]
[Authorize]
[Tags("NitroPlay")]
public sealed class NitroPlayNotificationsController : BaseJellyfinApiController
{
    private readonly NitroPlaySocialDbFactory _dbFactory;

    public NitroPlayNotificationsController(NitroPlaySocialDbFactory dbFactory)
    {
        _dbFactory = dbFactory;
    }

    [HttpGet("Notifications")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<NotificationListResponse>> GetNotifications(
        [FromQuery] bool unreadOnly = false,
        [FromQuery] int limit = 40,
        CancellationToken cancellationToken = default)
    {
        var userId = User.GetUserId();
        await using var db = _dbFactory.CreateDbContext();

        var unreadCount = await db.Notifications
            .CountAsync(n => n.UserId == userId && !n.IsRead, cancellationToken)
            .ConfigureAwait(false);

        var query = db.Notifications.AsNoTracking().Where(n => n.UserId == userId);
        if (unreadOnly)
        {
            query = query.Where(n => !n.IsRead);
        }

        var rows = await query
            .OrderByDescending(n => n.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new NotificationListResponse
        {
            UnreadCount = unreadCount,
            Items = rows.Select(n => new NotificationDto
            {
                Id = n.Id,
                Type = n.Type,
                Title = n.Title,
                Body = n.Body,
                ActionUrl = n.ActionUrl,
                PosterUrl = n.PosterUrl,
                ReferenceId = n.ReferenceId,
                IsRead = n.IsRead,
                CreatedAtUtc = n.CreatedAtUtc,
            }).ToList(),
        };
    }

    [HttpPost("Notifications/{id:guid}/Read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> MarkRead(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        await using var db = _dbFactory.CreateDbContext();
        var row = await db.Notifications.FirstOrDefaultAsync(n => n.Id == id && n.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (row is not null)
        {
            row.IsRead = true;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return NoContent();
    }

    [HttpPost("Notifications/ReadAll")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> MarkAllRead(CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        await using var db = _dbFactory.CreateDbContext();
        var unread = await db.Notifications.Where(n => n.UserId == userId && !n.IsRead).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var n in unread)
        {
            n.IsRead = true;
        }

        if (unread.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return NoContent();
    }

    [HttpGet("Me/Preferences")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserNotificationPrefsDto>> GetMyPreferences(CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        await using var db = _dbFactory.CreateDbContext();
        var prefs = await db.UserNotificationPrefs.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken).ConfigureAwait(false);
        return MapPrefs(prefs);
    }

    [HttpPut("Me/Preferences")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserNotificationPrefsDto>> UpdateMyPreferences(
        [FromBody] UserNotificationPrefsDto dto,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        await using var db = _dbFactory.CreateDbContext();
        var prefs = await db.UserNotificationPrefs.FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (prefs is null)
        {
            prefs = new UserNotificationPrefsEntity { UserId = userId };
            db.UserNotificationPrefs.Add(prefs);
        }

        prefs.Email = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email.Trim();
        prefs.TelegramChatId = string.IsNullOrWhiteSpace(dto.TelegramChatId) ? null : dto.TelegramChatId.Trim();
        prefs.WhatsAppPhone = string.IsNullOrWhiteSpace(dto.WhatsAppPhone) ? null : dto.WhatsAppPhone.Trim();
        prefs.WebhookUrl = string.IsNullOrWhiteSpace(dto.WebhookUrl) ? null : dto.WebhookUrl.Trim();
        prefs.NotifyInApp = dto.NotifyInApp;
        prefs.NotifyEmail = dto.NotifyEmail;
        prefs.NotifyExternal = dto.NotifyExternal;
        prefs.RatingScale = dto.RatingScale is "score_10" ? "score_10" : "stars_5";
        prefs.Bio = string.IsNullOrWhiteSpace(dto.Bio) ? null : dto.Bio.Trim();

        if (dto.SavedLocations is { Count: > 0 })
        {
            var cleaned = dto.SavedLocations
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(15)
                .ToList();
            prefs.SavedLocationsJson = JsonSerializer.Serialize(cleaned);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapPrefs(prefs);
    }

    private static UserNotificationPrefsDto MapPrefs(UserNotificationPrefsEntity? prefs)
    {
        var locations = new List<string> { "Em casa", "Cinema" };
        if (!string.IsNullOrWhiteSpace(prefs?.SavedLocationsJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(prefs.SavedLocationsJson);
                if (parsed is { Count: > 0 })
                {
                    locations = parsed;
                }
            }
            catch
            {
                // fallback to default locations
            }
        }

        return new UserNotificationPrefsDto
        {
            Email = prefs?.Email,
            TelegramChatId = prefs?.TelegramChatId,
            WhatsAppPhone = prefs?.WhatsAppPhone,
            WebhookUrl = prefs?.WebhookUrl,
            NotifyInApp = prefs?.NotifyInApp ?? true,
            NotifyEmail = prefs?.NotifyEmail ?? true,
            NotifyExternal = prefs?.NotifyExternal ?? true,
            RatingScale = prefs?.RatingScale ?? "stars_5",
            SavedLocations = locations,
            Bio = prefs?.Bio,
        };
    }
}
