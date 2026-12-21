using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api;
using Jellyfin.Api.Extensions;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NitroPlay.Social.Models;
using NitroPlay.Social.Services;

namespace NitroPlay.Social.Controllers;

[Route("NitroPlay")]
[Authorize]
[Tags("NitroPlay")]
public sealed class NitroPlayRequestsController : BaseJellyfinApiController
{
    private readonly MediaRequestService _requestService;

    public NitroPlayRequestsController(MediaRequestService requestService)
    {
        _requestService = requestService;
    }

    [HttpGet("Requests")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<MediaRequestDto>>> ListRequests(
        [FromQuery] string? status,
        [FromQuery] int skip = 0,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var userId = User.GetUserId();
        var list = await _requestService.ListRequestsAsync(userId, status, skip, limit, cancellationToken).ConfigureAwait(false);
        return list;
    }

    [HttpPost("Requests")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MediaRequestDto>> CreateOrVoteRequest(
        [FromBody] CreateMediaRequestDto request,
        CancellationToken cancellationToken)
    {
        if (request.TmdbId <= 0)
        {
            return BadRequest("TmdbId é obrigatório.");
        }

        var userId = User.GetUserId();
        var result = await _requestService.CreateOrVoteRequestAsync(userId, request, cancellationToken).ConfigureAwait(false);
        return result;
    }

    [HttpPost("Requests/{requestId:guid}/Vote")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MediaRequestDto>> ToggleVote(
        [FromRoute] Guid requestId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var updated = await _requestService.ToggleVoteAsync(requestId, userId, cancellationToken).ConfigureAwait(false);
        if (updated is null)
        {
            return NotFound();
        }

        return updated;
    }

    [HttpPatch("Requests/{requestId:guid}/Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MediaRequestDto>> UpdateStatus(
        [FromRoute] Guid requestId,
        [FromBody] UpdateMediaRequestStatusDto request,
        CancellationToken cancellationToken)
    {
        var adminUserId = User.GetUserId();
        var updated = await _requestService.UpdateStatusAsync(requestId, adminUserId, request, cancellationToken).ConfigureAwait(false);
        if (updated is null)
        {
            return NotFound();
        }

        return updated;
    }

    [HttpDelete("Requests/{requestId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteRequest(
        [FromRoute] Guid requestId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var deleted = await _requestService.DeleteRequestAsync(requestId, userId, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            return NotFound();
        }

        return NoContent();
    }
}
