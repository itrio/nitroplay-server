using System;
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
public sealed class NitroPlaySessionsController : BaseJellyfinApiController
{
    private readonly WatchSessionService _sessionService;

    public NitroPlaySessionsController(WatchSessionService sessionService)
    {
        _sessionService = sessionService;
    }

    [HttpPost("Sessions")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<WatchSessionDto>> CreateSession(
        [FromBody] CreateWatchSessionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.TmdbId <= 0)
        {
            return BadRequest("TmdbId é obrigatório.");
        }

        var userId = User.GetUserId();
        var created = await _sessionService.CreateSessionAsync(userId, request, cancellationToken).ConfigureAwait(false);
        return created;
    }

    [HttpGet("Sessions/{sessionId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WatchSessionDto>> GetSession(
        [FromRoute] Guid sessionId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var session = await _sessionService.GetSessionAsync(sessionId, userId, cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return NotFound();
        }

        return session;
    }

    [HttpPut("Sessions/{sessionId:guid}/Rating")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WatchSessionDto>> RateSession(
        [FromRoute] Guid sessionId,
        [FromBody] UpdateParticipantRatingRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var updated = await _sessionService.RateSessionAsync(sessionId, userId, request, cancellationToken).ConfigureAwait(false);
        if (updated is null)
        {
            return NotFound();
        }

        return updated;
    }

    [HttpDelete("Sessions/{sessionId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteSession(
        [FromRoute] Guid sessionId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var deleted = await _sessionService.DeleteSessionAsync(sessionId, userId, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            return NotFound();
        }

        return NoContent();
    }

    [HttpGet("Diary")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<WatchSessionDto>>> GetDiary(
        [FromQuery] Guid? userId,
        [FromQuery] int skip = 0,
        [FromQuery] int limit = 30,
        CancellationToken cancellationToken = default)
    {
        var currentUserId = User.GetUserId();
        var targetUserId = userId.HasValue && !userId.Value.Equals(Guid.Empty) ? userId.Value : currentUserId;
        var diary = await _sessionService.GetDiaryAsync(targetUserId, currentUserId, skip, limit, cancellationToken).ConfigureAwait(false);
        return diary;
    }

    [HttpGet("Prompts")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<PendingWatchPromptDto>>> GetPendingPrompts(CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var prompts = await _sessionService.GetPendingPromptsAsync(userId, cancellationToken).ConfigureAwait(false);
        return prompts;
    }

    [HttpPost("Prompts/{promptId:guid}/Dismiss")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> DismissPrompt(
        [FromRoute] Guid promptId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        await _sessionService.DismissPromptAsync(promptId, userId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    }
}
