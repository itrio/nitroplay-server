using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MimeKit;
using MimeKit.Utils;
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
        var fullActionUrl = ResolvePublicUrl(publicBase, actionPath);
        var absolutePosterUrl = ResolvePosterUrl(publicBase, posterUrl);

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
            var recipientEmail = prefs.Email.Trim();
            _ = SafeRunAsync(
                () => SendEmailAsync(settings, recipientEmail, type, title, body, fullActionUrl, absolutePosterUrl, publicBase, CancellationToken.None),
                $"SMTP email ({recipientEmail})");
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
                _ = SafeRunAsync(() => SendWebhookAsync(prefs.WebhookUrl, type, title, body, fullActionUrl, absolutePosterUrl), "User webhook");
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
        var fullActionUrl = ResolvePublicUrl(publicBase, actionPath);
        var absolutePosterUrl = ResolvePosterUrl(publicBase, posterUrl);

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
            _ = SafeRunAsync(() => SendWebhookAsync(settings.AdminWebhookUrl, type, title, body, fullActionUrl, absolutePosterUrl), "Admin webhook");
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
        var discoverUrl = $"{publicBase}/web/#/nitroplay/discover";
        const string title = "Teste de notificação da NitroPlay";
        const string body = "Se você recebeu esta mensagem, os envios de e-mail da NitroPlay estão configurados e funcionando perfeitamente.";

        if (settings.SmtpEnabled)
        {
            var targetEmail = !string.IsNullOrWhiteSpace(prefs?.Email)
                ? prefs.Email.Trim()
                : settings.SmtpFromEmail?.Trim();

            if (string.IsNullOrWhiteSpace(settings.SmtpHost) || string.IsNullOrWhiteSpace(settings.SmtpFromEmail))
            {
                results["smtp"] = "Erro: preencha o Host SMTP e o Email Remetente (From).";
            }
            else if (string.IsNullOrWhiteSpace(targetEmail))
            {
                results["smtp"] = "Erro: cadastre seu e-mail em Preferências para receber o teste.";
            }
            else
            {
                try
                {
                    await SendEmailAsync(settings, targetEmail, "test", title, body, discoverUrl, null, publicBase, ct).ConfigureAwait(false);
                    results["smtp"] = $"OK (enviado para {targetEmail})";
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "SMTP test delivery failed to {Recipient} via {Host}:{Port}", targetEmail, settings.SmtpHost, settings.SmtpPort);
                    results["smtp"] = "Erro: " + ex.Message;
                }
            }
        }

        if (settings.TelegramEnabled && !string.IsNullOrWhiteSpace(settings.TelegramBotToken) && !string.IsNullOrWhiteSpace(settings.TelegramAdminChatId))
        {
            try
            {
                await SendTelegramAsync(settings.TelegramBotToken, settings.TelegramAdminChatId, title, body, discoverUrl).ConfigureAwait(false);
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
                await SendEvolutionWhatsAppAsync(settings, settings.AdminWhatsAppPhone, title, body, discoverUrl).ConfigureAwait(false);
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
                await SendWebhookAsync(settings.AdminWebhookUrl, "test", title, body, discoverUrl, null).ConfigureAwait(false);
                results["webhook"] = "OK";
            }
            catch (Exception ex)
            {
                results["webhook"] = "Erro: " + ex.Message;
            }
        }

        return results;
    }

    private async Task SendEmailAsync(
        SocialAdminSettingsEntity s,
        string toEmail,
        string type,
        string title,
        string body,
        string actionUrl,
        string? posterUrl,
        string publicBase,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.SmtpHost) || string.IsNullOrWhiteSpace(s.SmtpFromEmail))
        {
            return;
        }

        var fromEmail = s.SmtpFromEmail.Trim();
        var fromName = string.IsNullOrWhiteSpace(s.SmtpFromName) ? "NitroPlay" : s.SmtpFromName.Trim();
        var senderDomain = ExtractDomain(fromEmail);

        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress(fromName, fromEmail));
        message.To.Add(MailboxAddress.Parse(toEmail));
        message.Subject = title;
        message.Date = DateTimeOffset.UtcNow;
        message.MessageId = MimeUtils.GenerateMessageId(senderDomain);

        var (badgeText, badgeColor, ctaLabel) = GetEmailPresentation(type);
        var settingsUrl = $"{publicBase}/web/#/nitroplay/settings";
        var logoUrl = $"{publicBase}/web/assets/img/banner-light.png";
        var hostLabel = ExtractHostLabel(publicBase);

        var bodyBuilder = new BodyBuilder
        {
            TextBody = BuildPlainTextEmail(title, body, actionUrl, settingsUrl),
            HtmlBody = BuildNitroPlayHtmlEmail(
                badgeText,
                badgeColor,
                title,
                body,
                ctaLabel,
                actionUrl,
                posterUrl,
                logoUrl,
                settingsUrl,
                hostLabel),
        };
        message.Body = bodyBuilder.ToMessageBody();

        var secureOption = ResolveSecureSocketOptions(s.SmtpPort, s.SmtpUseSsl);

        using var client = new SmtpClient
        {
            Timeout = 15000,
            LocalDomain = senderDomain,
        };

        await client.ConnectAsync(s.SmtpHost.Trim(), s.SmtpPort, secureOption, ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(s.SmtpUsername))
        {
            await client.AuthenticateAsync(s.SmtpUsername.Trim(), s.SmtpPassword ?? string.Empty, ct).ConfigureAwait(false);
        }

        await client.SendAsync(FormatOptions.Default, new SmtpSendRequest(message), ct).ConfigureAwait(false);
        await client.DisconnectAsync(true, ct).ConfigureAwait(false);

        _logger.LogInformation(
            "NitroPlay SMTP email sent to {Recipient} via {Host}:{Port} ({Security}) [type={Type}]",
            toEmail,
            s.SmtpHost,
            s.SmtpPort,
            secureOption,
            type);
    }

    private static SecureSocketOptions ResolveSecureSocketOptions(int port, bool useSsl)
    {
        if (!useSsl)
        {
            return SecureSocketOptions.None;
        }

        return port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
    }

    private static string ResolvePublicUrl(string publicBase, string? actionPath)
    {
        if (string.IsNullOrWhiteSpace(actionPath))
        {
            return $"{publicBase}/web/#/nitroplay/discover";
        }

        if (actionPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || actionPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return actionPath;
        }

        var cleanPath = actionPath.StartsWith('/') ? actionPath : "/" + actionPath;
        return publicBase + cleanPath;
    }

    private static string? ResolvePosterUrl(string publicBase, string? posterUrl)
    {
        if (string.IsNullOrWhiteSpace(posterUrl))
        {
            return null;
        }

        if (posterUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || posterUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return posterUrl;
        }

        var clean = posterUrl.StartsWith('/') ? posterUrl : "/" + posterUrl;
        return publicBase + clean;
    }

    private static string ExtractDomain(string email)
    {
        var atIdx = email.IndexOf('@', StringComparison.Ordinal);
        if (atIdx >= 0 && atIdx < email.Length - 1)
        {
            return email[(atIdx + 1)..].Trim();
        }

        return "nitroplay.c-lot.co";
    }

    private static string ExtractHostLabel(string publicBase)
    {
        return Uri.TryCreate(publicBase, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host
            : publicBase;
    }

    private static (string BadgeText, string BadgeColor, string CtaLabel) GetEmailPresentation(string type)
    {
        return type switch
        {
            "tagged_watch" => ("ASSISTIRAM JUNTOS", "#00a4dc", "Avaliar agora na NitroPlay"),
            "request_new" => ("NOVO PEDIDO", "#f2b01e", "Ver pedidos na NitroPlay"),
            "request_available" => ("JÁ DISPONÍVEL", "#4caf50", "Assistir na NitroPlay"),
            "request_update" => ("PEDIDO ATUALIZADO", "#00a4dc", "Ver pedidos na NitroPlay"),
            "rating" => ("NOVA AVALIAÇÃO", "#f2b01e", "Ver avaliação na NitroPlay"),
            "reaction" or "comment" => ("ATIVIDADE SOCIAL", "#00a4dc", "Abrir feed na NitroPlay"),
            "test" => ("TESTE DE CONEXÃO", "#4caf50", "Abrir a NitroPlay"),
            _ => ("NITROPLAY", "#00a4dc", "Abrir na NitroPlay"),
        };
    }

    private static string BuildPlainTextEmail(string title, string body, string actionUrl, string settingsUrl)
    {
        var sb = new StringBuilder();
        sb.AppendLine("NitroPlay");
        sb.AppendLine(new string('-', 32));
        sb.AppendLine();
        sb.AppendLine(title);
        sb.AppendLine();
        sb.AppendLine(body);
        sb.AppendLine();
        sb.AppendLine($"Abrir na NitroPlay: {actionUrl}");
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine($"Gerenciar notificações: {settingsUrl}");
        return sb.ToString();
    }

    private static string BuildNitroPlayHtmlEmail(
        string badgeText,
        string badgeColor,
        string title,
        string body,
        string ctaLabel,
        string actionUrl,
        string? posterUrl,
        string logoUrl,
        string settingsUrl,
        string hostLabel)
    {
        var encBadge = WebUtility.HtmlEncode(badgeText);
        var encTitle = WebUtility.HtmlEncode(title);
        var encBody = WebUtility.HtmlEncode(body);
        var encCta = WebUtility.HtmlEncode(ctaLabel);
        var encAction = WebUtility.HtmlEncode(actionUrl);
        var encLogo = WebUtility.HtmlEncode(logoUrl);
        var encSettings = WebUtility.HtmlEncode(settingsUrl);
        var encHost = WebUtility.HtmlEncode(hostLabel);

        var posterCell = string.IsNullOrWhiteSpace(posterUrl)
            ? string.Empty
            : $@"
                <td width=""126"" valign=""top"" style=""padding:0 20px 0 0;"">
                  <a href=""{encAction}"" style=""text-decoration:none;"">
                    <img src=""{WebUtility.HtmlEncode(posterUrl)}"" alt=""{encTitle}"" width=""112"" style=""display:block;width:112px;height:auto;border-radius:8px;border:1px solid #2e2e2e;background-color:#262626;"" />
                  </a>
                </td>";

        return $@"<!DOCTYPE html>
<html lang=""pt-BR"">
<head>
  <meta charset=""utf-8"" />
  <meta name=""viewport"" content=""width=device-width,initial-scale=1.0"" />
  <meta name=""color-scheme"" content=""dark"" />
  <title>{encTitle}</title>
</head>
<body style=""margin:0;padding:0;background-color:#101010;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,'Noto Sans',Helvetica,Arial,sans-serif;color:#f3f4f6;"">
  <div style=""display:none;max-height:0;overflow:hidden;opacity:0;color:transparent;"">{encBody}</div>
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"" style=""background-color:#101010;padding:28px 14px;"">
    <tr>
      <td align=""center"">
        <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"" style=""max-width:560px;background-color:#1c1c1c;border:1px solid #2c2c2c;border-radius:12px;overflow:hidden;"">
          <tr>
            <td style=""height:4px;background-color:#00a4dc;background-image:linear-gradient(90deg,#00a4dc 0%,#38bdf8 100%);font-size:0;line-height:0;"">&nbsp;</td>
          </tr>
          <tr>
            <td style=""padding:22px 26px 18px 26px;border-bottom:1px solid #2a2a2a;"">
              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
                <tr>
                  <td align=""left"" valign=""middle"">
                    <a href=""{encAction}"" style=""text-decoration:none;color:#ffffff;"">
                      <img src=""{encLogo}"" alt=""NitroPlay"" height=""32"" style=""display:block;height:32px;width:auto;border:0;"" />
                    </a>
                  </td>
                  <td align=""right"" valign=""middle"">
                    <span style=""display:inline-block;padding:4px 10px;border-radius:999px;background-color:#262626;border:1px solid {badgeColor};color:{badgeColor};font-size:11px;font-weight:700;letter-spacing:0.6px;line-height:1.2;"">{encBadge}</span>
                  </td>
                </tr>
              </table>
            </td>
          </tr>
          <tr>
            <td style=""padding:26px;"">
              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
                <tr>
                  {posterCell}
                  <td valign=""top"">
                    <h1 style=""margin:0 0 12px 0;font-size:20px;line-height:1.3;font-weight:700;color:#ffffff;"">{encTitle}</h1>
                    <p style=""margin:0 0 22px 0;font-size:15px;line-height:1.6;color:#d1d5db;"">{encBody}</p>
                    <table role=""presentation"" cellpadding=""0"" cellspacing=""0"" border=""0"">
                      <tr>
                        <td align=""center"" bgcolor=""#00a4dc"" style=""border-radius:8px;"">
                          <a href=""{encAction}"" target=""_blank"" style=""display:inline-block;padding:12px 22px;font-size:14px;font-weight:700;color:#ffffff;text-decoration:none;border-radius:8px;background-color:#00a4dc;"">{encCta}</a>
                        </td>
                      </tr>
                    </table>
                  </td>
                </tr>
              </table>
            </td>
          </tr>
          <tr>
            <td style=""padding:16px 26px 20px 26px;background-color:#151515;border-top:1px solid #262626;"">
              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" border=""0"">
                <tr>
                  <td style=""font-size:12px;line-height:1.5;color:#8b949e;"">
                    Enviado pela sua instância <strong style=""color:#c9d1d9;"">NitroPlay</strong> ({encHost}).<br />
                    <a href=""{encSettings}"" style=""color:#00a4dc;text-decoration:none;"">Gerenciar preferências de notificação</a>
                  </td>
                </tr>
              </table>
            </td>
          </tr>
        </table>
      </td>
    </tr>
  </table>
</body>
</html>";
    }

    private async Task SendTelegramAsync(string botToken, string chatId, string title, string body, string actionUrl)
    {
        var client = _httpClientFactory.CreateClient("NitroPlayNotifications");
        var text = $"*{title}*\n{body}\n\n{actionUrl}";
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
        var text = $"*{title}*\n\n{body}\n\n{actionUrl}";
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
