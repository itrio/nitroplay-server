using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using NitroPlay.Social.Models;

namespace NitroPlay.Social.Services;

public sealed class UserLookupHelper
{
    private readonly IUserManager _userManager;

    public UserLookupHelper(IUserManager userManager)
    {
        _userManager = userManager;
    }

    public UserSummaryDto GetSummary(Guid userId)
    {
        var user = _userManager.GetUserById(userId);
        return ToSummary(userId, user);
    }

    public List<UserSummaryDto> GetAllUsers()
    {
        return _userManager
            .GetUsers()
            .OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
            .Select(u => ToSummary(u.Id, u))
            .ToList();
    }

    public List<User> GetAdminUsers()
    {
        return _userManager
            .GetUsers()
            .Where(u => u.HasPermission(PermissionKind.IsAdministrator))
            .ToList();
    }

    public bool IsAdmin(Guid userId)
    {
        var user = _userManager.GetUserById(userId);
        return user is not null && user.HasPermission(PermissionKind.IsAdministrator);
    }

    public static UserSummaryDto ToSummary(Guid userId, User? user)
    {
        return new UserSummaryDto
        {
            Id = userId,
            Name = user?.Username ?? "Usuário",
            IsAdmin = user is not null && user.HasPermission(PermissionKind.IsAdministrator),
            AvatarUrl = $"/Users/{userId:N}/Images/Primary",
        };
    }
}
