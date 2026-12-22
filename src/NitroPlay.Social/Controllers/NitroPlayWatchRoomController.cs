using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api;
using Jellyfin.Api.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NitroPlay.Social.Models;
using NitroPlay.Social.Services;

namespace NitroPlay.Social.Controllers;

[Route("NitroPlay")]
[Authorize]
[Tags("NitroPlay")]
public sealed class NitroPlayWatchRoomController : BaseJellyfinApiController
{
    private readonly ActiveWatchRoomService _watchRoomService;

    public NitroPlayWatchRoomController(ActiveWatchRoomService watchRoomService)
    {
        _watchRoomService = watchRoomService;
    }

    [HttpGet("WatchRoom")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ActiveWatchRoomDto>> GetCurrentWatchRoom(
        [FromQuery] string? deviceId,
        [FromQuery] string? deviceName,
        [FromQuery] string? clientName,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var effectiveDeviceId = string.IsNullOrWhiteSpace(deviceId) ? User.GetDeviceId() : deviceId;
        var effectiveDeviceName = string.IsNullOrWhiteSpace(deviceName) ? User.GetDevice() : deviceName;
        var effectiveClientName = string.IsNullOrWhiteSpace(clientName) ? User.GetClient() : clientName;

        var room = await _watchRoomService
            .GetRoomAsync(userId, effectiveDeviceId, effectiveDeviceName, effectiveClientName, cancellationToken)
            .ConfigureAwait(false);
        return room;
    }

    [HttpPut("WatchRoom")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ActiveWatchRoomDto>> UpdateWatchRoom(
        [FromBody] UpdateWatchRoomRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var room = await _watchRoomService
            .SetRoomAsync(userId, User.GetDeviceId(), User.GetDevice(), User.GetClient(), request, cancellationToken)
            .ConfigureAwait(false);
        return room;
    }

    [HttpDelete("WatchRoom")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> ClearWatchRoom(
        [FromQuery] string? deviceId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var effectiveDeviceId = string.IsNullOrWhiteSpace(deviceId) ? User.GetDeviceId() : deviceId;
        await _watchRoomService.ClearRoomAsync(userId, effectiveDeviceId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    [HttpGet("Devices")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<DeviceLocationDto>>> ListDevices(CancellationToken cancellationToken)
    {
        var devices = await _watchRoomService.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
        return devices;
    }

    [HttpPut("Devices/{deviceId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceLocationDto>> RenameDevice(
        [FromRoute] string deviceId,
        [FromBody] RenameDeviceRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var updated = await _watchRoomService
            .RenameDeviceAsync(deviceId, request.CustomLocationName, userId, cancellationToken)
            .ConfigureAwait(false);
        return updated;
    }
}
