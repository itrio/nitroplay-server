using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api;
using Jellyfin.Api.Extensions;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;
using NitroPlay.Social.Services;

namespace NitroPlay.Social.Controllers;

[Route("NitroPlay/Admin")]
[Authorize(Policy = Policies.RequiresElevation)]
[Tags("NitroPlay")]
public sealed class NitroPlayAdminController : BaseJellyfinApiController
{
    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly NotificationDispatcher _notifications;
    private readonly UserLookupHelper _userLookup;

    public NitroPlayAdminController(
        NitroPlaySocialDbFactory dbFactory,
        NotificationDispatcher notifications,
        UserLookupHelper userLookup)
    {
        _dbFactory = dbFactory;
        _notifications = notifications;
        _userLookup = userLookup;
    }

    [HttpGet("Settings")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<SocialAdminSettingsDto>> GetSettings(CancellationToken cancellationToken)
    {
        await using var db = _dbFactory.CreateDbContext();
        var settings = await db.AdminSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, cancellationToken).ConfigureAwait(false);
        return MapMasked(settings);
    }

    [HttpPut("Settings")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<SocialAdminSettingsDto>> UpdateSettings(
        [FromBody] SocialAdminSettingsDto dto,
        CancellationToken cancellationToken)
    {
        await using var db = _dbFactory.CreateDbContext();
        var entity = await db.AdminSettings.FirstOrDefaultAsync(x => x.Id == 1, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            entity = new SocialAdminSettingsEntity { Id = 1 };
            db.AdminSettings.Add(entity);
        }

        entity.PublicBaseUrl = string.IsNullOrWhiteSpace(dto.PublicBaseUrl)
            ? "https://nitroplay.c-lot.co"
            : dto.PublicBaseUrl.Trim().TrimEnd('/');

        if (!string.IsNullOrWhiteSpace(dto.TmdbApiKey))
        {
            entity.TmdbApiKey = dto.TmdbApiKey.Trim();
        }

        entity.TmdbLanguage = string.IsNullOrWhiteSpace(dto.TmdbLanguage) ? "pt-BR" : dto.TmdbLanguage.Trim();

        entity.SmtpEnabled = dto.SmtpEnabled;
        entity.SmtpHost = TrimOrNull(dto.SmtpHost);
        entity.SmtpPort = dto.SmtpPort > 0 ? dto.SmtpPort : 587;
        entity.SmtpUseSsl = dto.SmtpUseSsl;
        entity.SmtpUsername = TrimOrNull(dto.SmtpUsername);
        if (!string.IsNullOrWhiteSpace(dto.SmtpPassword))
        {
            entity.SmtpPassword = dto.SmtpPassword;
        }

        entity.SmtpFromEmail = TrimOrNull(dto.SmtpFromEmail);
        entity.SmtpFromName = string.IsNullOrWhiteSpace(dto.SmtpFromName) ? "NitroPlay" : dto.SmtpFromName.Trim();

        entity.TelegramEnabled = dto.TelegramEnabled;
        if (!string.IsNullOrWhiteSpace(dto.TelegramBotToken))
        {
            entity.TelegramBotToken = dto.TelegramBotToken.Trim();
        }

        entity.TelegramAdminChatId = TrimOrNull(dto.TelegramAdminChatId);

        entity.EvolutionApiEnabled = dto.EvolutionApiEnabled;
        entity.EvolutionApiUrl = TrimOrNull(dto.EvolutionApiUrl)?.TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(dto.EvolutionApiKey))
        {
            entity.EvolutionApiKey = dto.EvolutionApiKey.Trim();
        }

        entity.EvolutionInstanceName = TrimOrNull(dto.EvolutionInstanceName);
        entity.AdminWhatsAppPhone = TrimOrNull(dto.AdminWhatsAppPhone);

        entity.WebhookEnabled = dto.WebhookEnabled;
        entity.AdminWebhookUrl = TrimOrNull(dto.AdminWebhookUrl);

        entity.TraktClientId = TrimOrNull(dto.TraktClientId);
        entity.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapMasked(entity);
    }

    [HttpPost("TestNotification")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<Dictionary<string, string>>> TestNotification(CancellationToken cancellationToken)
    {
        var adminUserId = User.GetUserId();
        var results = await _notifications.TestChannelsAsync(adminUserId, cancellationToken).ConfigureAwait(false);
        return results;
    }

    [HttpGet("Users")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<AdminUserContactDto>>> GetUsersContacts(CancellationToken cancellationToken)
    {
        var users = _userLookup.GetAllUsers();
        await using var db = _dbFactory.CreateDbContext();
        var prefsList = await db.UserNotificationPrefs.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var prefsMap = prefsList.ToDictionary(p => p.UserId);

        var result = users.Select(u =>
        {
            prefsMap.TryGetValue(u.Id, out var pref);
            return new AdminUserContactDto
            {
                User = u,
                Email = pref?.Email,
                NotifyEmail = pref?.NotifyEmail ?? true,
                NotifyInApp = pref?.NotifyInApp ?? true,
                NotifyExternal = pref?.NotifyExternal ?? true,
            };
        }).ToList();

        return result;
    }

    [HttpPut("Users/{userId:guid}/Contact")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<AdminUserContactDto>> UpdateUserContact(
        [FromRoute] Guid userId,
        [FromBody] UpdateAdminUserContactRequest request,
        CancellationToken cancellationToken)
    {
        await using var db = _dbFactory.CreateDbContext();
        var entity = await db.UserNotificationPrefs.FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            entity = new UserNotificationPrefsEntity
            {
                UserId = userId,
                NotifyInApp = true,
                NotifyEmail = request.NotifyEmail,
                NotifyExternal = true,
            };
            db.UserNotificationPrefs.Add(entity);
        }

        entity.Email = TrimOrNull(request.Email);
        entity.NotifyEmail = request.NotifyEmail;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new AdminUserContactDto
        {
            User = _userLookup.GetSummary(userId),
            Email = entity.Email,
            NotifyEmail = entity.NotifyEmail,
            NotifyInApp = entity.NotifyInApp,
            NotifyExternal = entity.NotifyExternal,
        };
    }

    private static string? TrimOrNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static SocialAdminSettingsDto MapMasked(SocialAdminSettingsEntity? s)
    {
        var envTmdb = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NITROPLAY_TMDB_API_KEY"));
        return new SocialAdminSettingsDto
        {
            PublicBaseUrl = s?.PublicBaseUrl ?? "https://nitroplay.c-lot.co",
            TmdbApiKey = null,
            HasTmdbApiKey = !string.IsNullOrWhiteSpace(s?.TmdbApiKey) || envTmdb,
            TmdbLanguage = s?.TmdbLanguage ?? "pt-BR",
            SmtpEnabled = s?.SmtpEnabled ?? false,
            SmtpHost = s?.SmtpHost,
            SmtpPort = s?.SmtpPort ?? 587,
            SmtpUseSsl = s?.SmtpUseSsl ?? true,
            SmtpUsername = s?.SmtpUsername,
            SmtpPassword = null,
            HasSmtpPassword = !string.IsNullOrWhiteSpace(s?.SmtpPassword),
            SmtpFromEmail = s?.SmtpFromEmail,
            SmtpFromName = s?.SmtpFromName ?? "NitroPlay",
            TelegramEnabled = s?.TelegramEnabled ?? false,
            TelegramBotToken = null,
            HasTelegramBotToken = !string.IsNullOrWhiteSpace(s?.TelegramBotToken),
            TelegramAdminChatId = s?.TelegramAdminChatId,
            EvolutionApiEnabled = s?.EvolutionApiEnabled ?? false,
            EvolutionApiUrl = s?.EvolutionApiUrl,
            EvolutionApiKey = null,
            HasEvolutionApiKey = !string.IsNullOrWhiteSpace(s?.EvolutionApiKey),
            EvolutionInstanceName = s?.EvolutionInstanceName,
            AdminWhatsAppPhone = s?.AdminWhatsAppPhone,
            WebhookEnabled = s?.WebhookEnabled ?? false,
            AdminWebhookUrl = s?.AdminWebhookUrl,
            TraktClientId = s?.TraktClientId,
        };
    }
}
