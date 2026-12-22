using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using NitroPlay.Social.Data;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Services;

public sealed class ActiveWatchRoomService
{
    private static readonly TimeSpan RoomTtl = TimeSpan.FromHours(12);

    private readonly NitroPlaySocialDbFactory _dbFactory;
    private readonly UserLookupHelper _userLookup;
    private readonly IUserManager _userManager;

    public ActiveWatchRoomService(
        NitroPlaySocialDbFactory dbFactory,
        UserLookupHelper userLookup,
        IUserManager userManager)
    {
        _dbFactory = dbFactory;
        _userLookup = userLookup;
        _userManager = userManager;
    }

    public async Task<ActiveWatchRoomDto> GetRoomAsync(
        Guid userId,
        string? deviceId,
        string? deviceName,
        string? clientName,
        CancellationToken ct)
    {
        var normDeviceId = NormalizeDeviceId(deviceId, userId);
        await using var db = _dbFactory.CreateDbContext();

        var device = await UpsertDeviceLocationInternalAsync(db, normDeviceId, deviceName, clientName, null, userId, ct).ConfigureAwait(false);
        var room = await db.ActiveWatchRooms
            .FirstOrDefaultAsync(r => r.UserId == userId && r.DeviceId == normDeviceId, ct)
            .ConfigureAwait(false);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var locationLabel = GetEffectiveLocation(device, deviceName, clientName);
        var isCustom = !string.IsNullOrWhiteSpace(device.CustomLocationName);

        if (room is null || room.ExpiresAtUtc <= DateTime.UtcNow)
        {
            return new ActiveWatchRoomDto
            {
                DeviceId = normDeviceId,
                DeviceName = device.DefaultDeviceName ?? deviceName,
                LocationLabel = locationLabel,
                IsCustomLocation = isCustom,
                IsActive = false,
            };
        }

        var ids = ParseGuidList(room.CompanionUserIdsJson)
            .Where(id => !id.Equals(userId) && !id.Equals(Guid.Empty) && _userManager.GetUserById(id) is not null)
            .Distinct()
            .ToList();

        return new ActiveWatchRoomDto
        {
            DeviceId = normDeviceId,
            DeviceName = device.DefaultDeviceName ?? deviceName,
            LocationLabel = locationLabel,
            IsCustomLocation = isCustom,
            IsActive = ids.Count > 0,
            CompanionUserIds = ids,
            Companions = ids.Select(id => _userLookup.GetSummary(id)).ToList(),
            StartedAtUtc = room.StartedAtUtc,
            ExpiresAtUtc = room.ExpiresAtUtc,
        };
    }

    public async Task<ActiveWatchRoomDto> SetRoomAsync(
        Guid userId,
        string? deviceId,
        string? deviceName,
        string? clientName,
        UpdateWatchRoomRequest request,
        CancellationToken ct)
    {
        var effectiveDeviceId = NormalizeDeviceId(
            !string.IsNullOrWhiteSpace(request.DeviceId) ? request.DeviceId : deviceId,
            userId);
        var effectiveDeviceName = !string.IsNullOrWhiteSpace(request.DeviceName) ? request.DeviceName : deviceName;
        var effectiveClientName = !string.IsNullOrWhiteSpace(request.ClientName) ? request.ClientName : clientName;

        var validCompanions = (request.CompanionUserIds ?? new List<Guid>())
            .Where(id => !id.Equals(Guid.Empty) && !id.Equals(userId) && _userManager.GetUserById(id) is not null)
            .Distinct()
            .ToList();

        await using var db = _dbFactory.CreateDbContext();
        var device = await UpsertDeviceLocationInternalAsync(
            db,
            effectiveDeviceId,
            effectiveDeviceName,
            effectiveClientName,
            request.CustomLocationName,
            userId,
            ct).ConfigureAwait(false);

        var locationLabel = GetEffectiveLocation(device, effectiveDeviceName, effectiveClientName);
        var now = DateTime.UtcNow;

        var room = await db.ActiveWatchRooms
            .FirstOrDefaultAsync(r => r.UserId == userId && r.DeviceId == effectiveDeviceId, ct)
            .ConfigureAwait(false);

        if (room is null)
        {
            room = new ActiveWatchRoomEntity
            {
                UserId = userId,
                DeviceId = effectiveDeviceId,
                StartedAtUtc = now,
            };
            db.ActiveWatchRooms.Add(room);
        }
        else if (room.ExpiresAtUtc <= now || ParseGuidList(room.CompanionUserIdsJson).Count == 0)
        {
            room.StartedAtUtc = now;
        }

        room.CompanionUserIdsJson = JsonSerializer.Serialize(validCompanions);
        room.DeviceName = device.DefaultDeviceName ?? effectiveDeviceName;
        room.LocationLabel = locationLabel;
        room.UpdatedAtUtc = now;
        room.ExpiresAtUtc = validCompanions.Count > 0 ? now.Add(RoomTtl) : now;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return new ActiveWatchRoomDto
        {
            DeviceId = effectiveDeviceId,
            DeviceName = room.DeviceName,
            LocationLabel = locationLabel,
            IsCustomLocation = !string.IsNullOrWhiteSpace(device.CustomLocationName),
            IsActive = validCompanions.Count > 0,
            CompanionUserIds = validCompanions,
            Companions = validCompanions.Select(id => _userLookup.GetSummary(id)).ToList(),
            StartedAtUtc = validCompanions.Count > 0 ? room.StartedAtUtc : null,
            ExpiresAtUtc = validCompanions.Count > 0 ? room.ExpiresAtUtc : null,
        };
    }

    public async Task ClearRoomAsync(Guid userId, string? deviceId, CancellationToken ct)
    {
        var effectiveDeviceId = NormalizeDeviceId(deviceId, userId);
        await using var db = _dbFactory.CreateDbContext();
        var room = await db.ActiveWatchRooms
            .FirstOrDefaultAsync(r => r.UserId == userId && r.DeviceId == effectiveDeviceId, ct)
            .ConfigureAwait(false);

        if (room is not null)
        {
            room.CompanionUserIdsJson = "[]";
            room.UpdatedAtUtc = DateTime.UtcNow;
            room.ExpiresAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<(List<Guid> CompanionIds, string LocationLabel)> ResolveForPlaybackAsync(
        Guid userId,
        string? deviceId,
        string? deviceName,
        string? clientName,
        CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var now = DateTime.UtcNow;

        DeviceLocationEntity? device = null;
        ActiveWatchRoomEntity? room = null;

        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            var trimmedId = deviceId.Trim();
            device = await UpsertDeviceLocationInternalAsync(db, trimmedId, deviceName, clientName, null, userId, ct).ConfigureAwait(false);
            room = await db.ActiveWatchRooms
                .FirstOrDefaultAsync(r => r.UserId == userId && r.DeviceId == trimmedId && r.ExpiresAtUtc > now, ct)
                .ConfigureAwait(false);
        }

        // Fallback: if exact deviceId didn't match an active room, check the user's latest active room within 6h
        if (room is null)
        {
            var recentCutoff = now.AddHours(-6);
            var fallbackRoom = await db.ActiveWatchRooms
                .Where(r => r.UserId == userId && r.ExpiresAtUtc > now && r.UpdatedAtUtc > recentCutoff)
                .OrderByDescending(r => r.UpdatedAtUtc)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

            if (fallbackRoom is not null && (string.IsNullOrWhiteSpace(deviceId) || string.Equals(fallbackRoom.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)))
            {
                room = fallbackRoom;
            }
        }

        var companions = new List<Guid>();
        if (room is not null)
        {
            companions = ParseGuidList(room.CompanionUserIdsJson)
                .Where(id => !id.Equals(Guid.Empty) && !id.Equals(userId) && _userManager.GetUserById(id) is not null)
                .Distinct()
                .ToList();

            if (companions.Count > 0)
            {
                // Sliding expiration while people keep watching together!
                room.UpdatedAtUtc = now;
                room.ExpiresAtUtc = now.Add(RoomTtl);
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var location = device is not null
            ? GetEffectiveLocation(device, deviceName, clientName)
            : (!string.IsNullOrWhiteSpace(room?.LocationLabel)
                ? room.LocationLabel
                : BuildFriendlyDefaultLocation(deviceName, clientName));

        return (companions, location);
    }

    public async Task<List<DeviceLocationDto>> ListDevicesAsync(CancellationToken ct)
    {
        await using var db = _dbFactory.CreateDbContext();
        var rows = await db.DeviceLocations
            .AsNoTracking()
            .OrderByDescending(d => d.UpdatedAtUtc)
            .Take(50)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows.Select(d => new DeviceLocationDto
        {
            DeviceId = d.DeviceId,
            DefaultDeviceName = d.DefaultDeviceName,
            CustomLocationName = d.CustomLocationName,
            EffectiveLocation = GetEffectiveLocation(d, d.DefaultDeviceName, d.ClientName),
            ClientName = d.ClientName,
            UpdatedAtUtc = d.UpdatedAtUtc,
        }).ToList();
    }

    public async Task<DeviceLocationDto> RenameDeviceAsync(string deviceId, string? customLocationName, Guid userId, CancellationToken ct)
    {
        var trimmedId = deviceId.Trim();
        await using var db = _dbFactory.CreateDbContext();
        var entity = await db.DeviceLocations.FirstOrDefaultAsync(d => d.DeviceId == trimmedId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            entity = new DeviceLocationEntity
            {
                DeviceId = trimmedId,
                LastUserId = userId,
            };
            db.DeviceLocations.Add(entity);
        }

        entity.CustomLocationName = string.IsNullOrWhiteSpace(customLocationName) ? null : customLocationName.Trim();
        entity.UpdatedAtUtc = DateTime.UtcNow;

        // Also update any active rooms pointing to this device
        var rooms = await db.ActiveWatchRooms.Where(r => r.DeviceId == trimmedId).ToListAsync(ct).ConfigureAwait(false);
        var effectiveLoc = GetEffectiveLocation(entity, entity.DefaultDeviceName, entity.ClientName);
        foreach (var room in rooms)
        {
            room.LocationLabel = effectiveLoc;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return new DeviceLocationDto
        {
            DeviceId = entity.DeviceId,
            DefaultDeviceName = entity.DefaultDeviceName,
            CustomLocationName = entity.CustomLocationName,
            EffectiveLocation = effectiveLoc,
            ClientName = entity.ClientName,
            UpdatedAtUtc = entity.UpdatedAtUtc,
        };
    }

    private static async Task<DeviceLocationEntity> UpsertDeviceLocationInternalAsync(
        NitroPlaySocialDbContext db,
        string deviceId,
        string? deviceName,
        string? clientName,
        string? customLocationName,
        Guid userId,
        CancellationToken ct)
    {
        var entity = await db.DeviceLocations.FirstOrDefaultAsync(d => d.DeviceId == deviceId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            entity = new DeviceLocationEntity
            {
                DeviceId = deviceId,
                DefaultDeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim(),
                ClientName = string.IsNullOrWhiteSpace(clientName) ? null : clientName.Trim(),
                LastUserId = userId,
                UpdatedAtUtc = DateTime.UtcNow,
            };
            db.DeviceLocations.Add(entity);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                entity.DefaultDeviceName = deviceName.Trim();
            }

            if (!string.IsNullOrWhiteSpace(clientName))
            {
                entity.ClientName = clientName.Trim();
            }

            entity.LastUserId = userId;
            entity.UpdatedAtUtc = DateTime.UtcNow;
        }

        if (customLocationName is not null)
        {
            entity.CustomLocationName = string.IsNullOrWhiteSpace(customLocationName) ? null : customLocationName.Trim();
        }

        return entity;
    }

    private static string NormalizeDeviceId(string? deviceId, Guid userId)
    {
        return string.IsNullOrWhiteSpace(deviceId)
            ? $"user-{userId:N}"
            : deviceId.Trim();
    }

    private static string GetEffectiveLocation(DeviceLocationEntity entity, string? deviceName, string? clientName)
    {
        if (!string.IsNullOrWhiteSpace(entity.CustomLocationName))
        {
            return entity.CustomLocationName;
        }

        return BuildFriendlyDefaultLocation(entity.DefaultDeviceName ?? deviceName, entity.ClientName ?? clientName);
    }

    public static string BuildFriendlyDefaultLocation(string? deviceName, string? clientName)
    {
        var dev = (deviceName ?? string.Empty).Trim();
        var cli = (clientName ?? string.Empty).Trim();

        if (!string.IsNullOrWhiteSpace(dev))
        {
            if (dev.Contains("Samsung", StringComparison.OrdinalIgnoreCase) || cli.Contains("Tizen", StringComparison.OrdinalIgnoreCase))
            {
                return $"TV Samsung ({dev})";
            }

            if (cli.Contains("Android TV", StringComparison.OrdinalIgnoreCase) || dev.Contains("SHIELD", StringComparison.OrdinalIgnoreCase) || dev.Contains("Chromecast", StringComparison.OrdinalIgnoreCase) || dev.Contains("TV", StringComparison.OrdinalIgnoreCase))
            {
                return dev;
            }

            return dev;
        }

        if (!string.IsNullOrWhiteSpace(cli))
        {
            return cli;
        }

        return "NitroPlay";
    }

    private static List<Guid> ParseGuidList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new List<Guid>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<Guid>>(json) ?? new List<Guid>();
        }
        catch
        {
            return new List<Guid>();
        }
    }
}
