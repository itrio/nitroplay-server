using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NitroPlay.Social.Data;

namespace NitroPlay.Social.Services;

public sealed class NotificationDispatcher
{
    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly UserLookupHelper _userLookup;
    private readonly ILogger<NotificationDispatcher> _logger;

    public NotificationDispatcher(
        NitroPlaySocialDbFactory dbFactory,
        IHttpClientFactory httpClientFactory,
        UserLookupHelper userLookup,
        ILogger<NotificationDispatcher> logger)
    {
        _dbFactory = dbFactory;
        _httpClientFactory = httpClientFactory;
        _userLookup = userLookup;
        _logger = logger;
    }

    public async Task NotifyUserAsync(
        Guid userId,
        string type,
        string title,
        string body,
        string? actionPath = null,
        string? posterUrl = null,
        Guid? referenceId = null,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var settings = await db.AdminSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct).ConfigureAwait(false);
        var prefs = await db.UserNotificationPrefs.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, ct).ConfigureAwait(false);

        var publicBase = (settings?.PublicBaseUrl ?? "https://nitroplay.c-lot.co").TrimEnd('/');
        var fullActionUrl = string.IsNullOrWhiteSpace(actionPath)
            ? publicBase
            : (actionPath.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? actionPath : publicBase + actionPath);

        if (prefs?.NotifyInApp != false)
        {
            db.Notifications.Add(new NotificationEntity
            {
                UserId = userId,
                Type = type,
                Title = title,
                Body = body,
                ActionUrl = actionPath,
                PosterUrl = posterUrl,
                ReferenceId = referenceId,
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        if (settings is null)
        {
            return;
        }

        // Dispatch external channels asynchronously without failing the primary request
        if (prefs?.NotifyEmail == true && settings.SmtpEnabled && !string.IsNullOrWhiteSpace(prefs.Email))
        {
            _ = SafeRunAsync(() => SendEmailAsync(settings, prefs.Email, title, body, fullActionUrl, posterUrl), "SMTP email");
        }

        if (prefs?.NotifyExternal != false)
        {
            if (settings.TelegramEnabled && !string.IsNullOrWhiteSpace(settings.TelegramBotToken) && !string.IsNullOrWhiteSpace(prefs?.TelegramChatId))
            {
                _ = SafeRunAsync(() => SendTelegramAsync(settings.TelegramBotToken, prefs.TelegramChatId, title, body, fullActionUrl), "Telegram user");
            }

            if (settings.EvolutionApiEnabled && !string.IsNullOrWhiteSpace(prefs?.WhatsAppPhone))
            {
                _ = SafeRunAsync(() => SendEvolutionWhatsAppAsync(settings, prefs.WhatsAppPhone, title, body, fullActionUrl), "WhatsApp user");
            }

            if (!string.IsNullOrWhiteSpace(prefs?.WebhookUrl))
            {
                _ = SafeRunAsync(() => SendWebhookAsync(prefs.WebhookUrl, type, title, body, fullActionUrl, posterUrl), "User webhook");
            }
        }
    }

    public async Task NotifyAdminsAsync(
        string type,
        string title,
        string body,
        string? actionPath = null,
        string? posterUrl = null,
        Guid? referenceId = null,
        CancellationToken ct = default)
    {
        var admins = _userLookup.GetAdminUsers();
        foreach (var admin in admins)
        {
            await NotifyUserAsync(admin.Id, type, title, body, actionPath, posterUrl, referenceId, ct).ConfigureAwait(false);
        }

        await using var db = _dbFactory.CreateDbContext();
        var settings = await db.AdminSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct).ConfigureAwait(false);
        if (settings is null)
        {
            return;
        }

        var publicBase = (settings.PublicBaseUrl ?? "https://nitroplay.c-lot.co").TrimEnd('/');
        var fullActionUrl = string.IsNullOrWhiteSpace(actionPath) ? publicBase : publicBase + actionPath;

        if (settings.TelegramEnabled && !string.IsNullOrWhiteSpace(settings.TelegramBotToken) && !string.IsNullOrWhiteSpace(settings.TelegramAdminChatId))
        {
            _ = SafeRunAsync(() => SendTelegramAsync(settings.TelegramBotToken, settings.TelegramAdminChatId, title, body, fullActionUrl), "Telegram admin");
        }

        if (settings.EvolutionApiEnabled && !string.IsNullOrWhiteSpace(settings.AdminWhatsAppPhone))
        {
            _ = SafeRunAsync(() => SendEvolutionWhatsAppAsync(settings, settings.AdminWhatsAppPhone, title, body, fullActionUrl), "WhatsApp admin");
        }

        if (settings.WebhookEnabled && !string.IsNullOrWhiteSpace(settings.AdminWebhookUrl))
        {
            _ = SafeRunAsync(() => SendWebhookAsync(settings.AdminWebhookUrl, type, title, body, fullActionUrl, posterUrl), "Admin webhook");
        }
    }

    public async Task<Dictionary<string, string>> TestChannelsAsync(Guid adminUserId, CancellationToken ct)
    {
        var results = new Dictionary<string, string>();
        await using var db = _dbFactory.CreateDbContext();
        var settings = await db.AdminSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct).ConfigureAwait(false);
        var prefs = await db.UserNotificationPrefs.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == adminUserId, ct).ConfigureAwait(false);

        if (settings is null)
        {
            results["error"] = "Configurações não encontradas.";
            return results;
        }

        var publicBase = (settings.PublicBaseUrl ?? "https://nitroplay.c-lot.co").TrimEnd('/');
        const string title = "Teste de Notificação — NitroPlay";
        const string body = "Se você recebeu esta mensagem, as notificações da NitroPlay estão funcionando perfeitamente!";

        if (settings.SmtpEnabled && !string.IsNullOrWhiteSpace(prefs?.Email))
        {
            try
            {
                await SendEmailAsync(settings, prefs.Email, title, body, publicBase, null).ConfigureAwait(false);
                results["smtp"] = "OK";
            }
            catch (Exception ex)
            {
                results["smtp"] = "Erro: " + ex.Message;
            }
        }

        if (settings.TelegramEnabled && !string.IsNullOrWhiteSpace(settings.TelegramBotToken) && !string.IsNullOrWhiteSpace(settings.TelegramAdminChatId))
        {
            try
            {
                await SendTelegramAsync(settings.TelegramBotToken, settings.TelegramAdminChatId, title, body, publicBase).ConfigureAwait(false);
                results["telegram"] = "OK";
            }
            catch (Exception ex)
            {
                results["telegram"] = "Erro: " + ex.Message;
            }
        }

        if (settings.EvolutionApiEnabled && !string.IsNullOrWhiteSpace(settings.AdminWhatsAppPhone))
        {
            try
            {
                await SendEvolutionWhatsAppAsync(settings, settings.AdminWhatsAppPhone, title, body, publicBase).ConfigureAwait(false);
                results["whatsapp"] = "OK";
            }
            catch (Exception ex)
            {
                results["whatsapp"] = "Erro: " + ex.Message;
            }
        }

        if (settings.WebhookEnabled && !string.IsNullOrWhiteSpace(settings.AdminWebhookUrl))
        {
            try
            {
                await SendWebhookAsync(settings.AdminWebhookUrl, "test", title, body, publicBase, null).ConfigureAwait(false);
                results["webhook"] = "OK";
            }
            catch (Exception ex)
            {
                results["webhook"] = "Erro: " + ex.Message;
            }
        }

        return results;
    }

    private async Task SendEmailAsync(SocialAdminSettingsEntity s, string toEmail, string title, string body, string actionUrl, string? posterUrl)
    {
        if (string.IsNullOrWhiteSpace(s.SmtpHost) || string.IsNullOrWhiteSpace(s.SmtpFromEmail))
        {
            return;
        }

        using var client = new SmtpClient(s.SmtpHost, s.SmtpPort)
        {
            EnableSsl = s.SmtpUseSsl,
            Timeout = 15000,
        };

        if (!string.IsNullOrWhiteSpace(s.SmtpUsername))
        {
            client.Credentials = new NetworkCredential(s.SmtpUsername, s.SmtpPassword ?? string.Empty);
        }

        var posterHtml = string.IsNullOrWhiteSpace(posterUrl)
            ? string.Empty
            : $"<div style='margin-bottom:16px;text-align:center;'><img src='{WebUtility.HtmlEncode(posterUrl)}' alt='' style='max-width:160px;border-radius:10px;'/></div>";

        var html = $@"
<div style='font-family:-apple-system,BlinkMacSystemFont,Segoe UI,Roboto,sans-serif;background:#0b1b36;color:#f3f6fb;padding:28px;border-radius:14px;max-width:520px;margin:0 auto;'>
  <div style='font-size:20px;font-weight:800;color:#ff9b26;margin-bottom:12px;'>NitroPlay</div>
  {posterHtml}
  <h2 style='margin:0 0 10px 0;font-size:18px;color:#ffffff;'>{WebUtility.HtmlEncode(title)}</h2>
  <p style='margin:0 0 20px 0;line-height:1.5;color:#d6e2f5;'>{WebUtility.HtmlEncode(body)}</p>
  <a href='{WebUtility.HtmlEncode(actionUrl)}' style='display:inline-block;background:#ff9b26;color:#0b1b36;text-decoration:none;font-weight:700;padding:12px 22px;border-radius:8px;'>Abrir no NitroPlay</a>
</div>";

        using var msg = new MailMessage
        {
            From = new MailAddress(s.SmtpFromEmail, s.SmtpFromName ?? "NitroPlay"),
            Subject = title,
            Body = html,
            IsBodyHtml = true,
        };
        msg.To.Add(toEmail);

        await client.SendMailAsync(msg).ConfigureAwait(false);
    }

    private async Task SendTelegramAsync(string botToken, string chatId, string title, string body, string actionUrl)
    {
        var client = _httpClientFactory.CreateClient("NitroPlayNotifications");
        var text = $"🎬 *{title}*\n{body}\n\n🔗 {actionUrl}";
        var payload = JsonSerializer.Serialize(new
        {
            chat_id = chatId,
            text,
            parse_mode = "Markdown",
        });

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await client.PostAsync($"https://api.telegram.org/bot{botToken}/sendMessage", content).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    private async Task SendEvolutionWhatsAppAsync(SocialAdminSettingsEntity s, string phone, string title, string body, string actionUrl)
    {
        if (string.IsNullOrWhiteSpace(s.EvolutionApiUrl) || string.IsNullOrWhiteSpace(s.EvolutionInstanceName))
        {
            return;
        }

        var client = _httpClientFactory.CreateClient("NitroPlayNotifications");
        var baseUrl = s.EvolutionApiUrl.TrimEnd('/');
        var url = $"{baseUrl}/message/sendText/{Uri.EscapeDataString(s.EvolutionInstanceName)}";
        var text = $"🎬 *{title}*\n\n{body}\n\n{actionUrl}";
        var payload = JsonSerializer.Serialize(new
        {
            number = phone,
            text,
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(s.EvolutionApiKey))
        {
            req.Headers.Add("apikey", s.EvolutionApiKey);
        }

        using var resp = await client.SendAsync(req).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    private async Task SendWebhookAsync(string webhookUrl, string type, string title, string body, string actionUrl, string? posterUrl)
    {
        var client = _httpClientFactory.CreateClient("NitroPlayNotifications");
        var payload = JsonSerializer.Serialize(new
        {
            source = "NitroPlay",
            type,
            title,
            body,
            actionUrl,
            posterUrl,
            content = $"**{title}**\n{body}\n{actionUrl}", // Discord compatible
            timestamp = DateTime.UtcNow,
        });

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await client.PostAsync(webhookUrl, content).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    private async Task SafeRunAsync(Func<Task> action, string channel)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispatch NitroPlay notification via {Channel}", channel);
        }
    }
}
