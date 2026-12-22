using System;
using Microsoft.Extensions.DependencyInjection;
using NitroPlay.Social.Data;
using NitroPlay.Social.Services;

namespace NitroPlay.Social;

public static class NitroPlaySocialServiceExtensions
{
    public static IServiceCollection AddNitroPlaySocial(this IServiceCollection services)
    {
        services.AddHttpClient("NitroPlayTmdb", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("NitroPlay/12.4");
        });

        services.AddHttpClient("NitroPlayNotifications", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("NitroPlay/12.4");
        });

        services.AddHttpClient("NitroPlayTrakt", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("NitroPlay/12.4");
        });

        services.AddSingleton<NitroPlaySocialDbFactory>();
        services.AddSingleton<UserLookupHelper>();
        services.AddSingleton<NotificationDispatcher>();
        services.AddSingleton<TmdbService>();
        services.AddSingleton<ActiveWatchRoomService>();
        services.AddSingleton<WatchSessionService>();
        services.AddSingleton<MediaRequestService>();
        services.AddSingleton<SocialFeedService>();
        services.AddSingleton<TraktImportService>();
        services.AddHostedService<NitroPlayEventHostedService>();

        return services;
    }
}
