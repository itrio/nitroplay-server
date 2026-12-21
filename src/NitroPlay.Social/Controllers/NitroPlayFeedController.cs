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
public sealed class NitroPlayFeedController : BaseJellyfinApiController
{
    private readonly SocialFeedService _feedService;
    private readonly UserLookupHelper _userLookup;

    public NitroPlayFeedController(SocialFeedService feedService, UserLookupHelper userLookup)
    {
        _feedService = feedService;
        _userLookup = userLookup;
    }

    [HttpGet("Feed")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<ActivityFeedItemDto>>> GetFeed(
        [FromQuery] Guid? userId,
        [FromQuery] string? type,
        [FromQuery] int skip = 0,
        [FromQuery] int limit = 25,
        CancellationToken cancellationToken = default)
    {
        var currentUserId = User.GetUserId();
        var items = await _feedService.GetFeedAsync(currentUserId, userId, type, skip, limit, cancellationToken).ConfigureAwait(false);
        return items;
    }

    [HttpPost("Feed/{eventId:guid}/Reactions")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<Dictionary<string, int>>> ToggleReaction(
        [FromRoute] Guid eventId,
        [FromBody] AddReactionRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var counts = await _feedService.ToggleReactionAsync(eventId, userId, request.Emoji, cancellationToken).ConfigureAwait(false);
        return counts;
    }

    [HttpPost("Feed/{eventId:guid}/Comments")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ActivityCommentDto>> AddComment(
        [FromRoute] Guid eventId,
        [FromBody] AddCommentRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var comment = await _feedService.AddCommentAsync(eventId, userId, request, cancellationToken).ConfigureAwait(false);
        if (comment is null)
        {
            return BadRequest("Comentário vazio ou evento não encontrado.");
        }

        return comment;
    }

    [HttpDelete("Feed/Comments/{commentId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteComment(
        [FromRoute] Guid commentId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var deleted = await _feedService.DeleteCommentAsync(commentId, userId, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            return NotFound();
        }

        return NoContent();
    }

    [HttpGet("Users")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<List<UserSummaryDto>> GetUsers()
    {
        return _userLookup.GetAllUsers();
    }

    [HttpGet("Users/{userId:guid}/Profile")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserSocialProfileDto>> GetUserProfile(
        [FromRoute] Guid userId,
        CancellationToken cancellationToken)
    {
        var viewerId = User.GetUserId();
        var profile = await _feedService.GetUserProfileAsync(userId, viewerId, cancellationToken).ConfigureAwait(false);
        return profile;
    }

    [HttpGet("Watchlist")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<MediaSummaryDto>>> GetWatchlist(
        [FromQuery] Guid? userId,
        CancellationToken cancellationToken)
    {
        var viewerId = User.GetUserId();
        var targetId = userId.HasValue && !userId.Value.Equals(Guid.Empty) ? userId.Value : viewerId;
        var list = await _feedService.GetWatchlistAsync(targetId, viewerId, cancellationToken).ConfigureAwait(false);
        return list;
    }

    [HttpPost("Watchlist/{mediaType}/{tmdbId:int}/Toggle")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<WatchlistToggleResultDto>> ToggleWatchlist(
        [FromRoute] string mediaType,
        [FromRoute] int tmdbId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var inWatchlist = await _feedService.ToggleWatchlistAsync(userId, tmdbId, mediaType, cancellationToken).ConfigureAwait(false);
        return new WatchlistToggleResultDto { InWatchlist = inWatchlist };
    }

    [HttpGet("Lists")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<CustomListDto>>> GetLists(
        [FromQuery] Guid? userId,
        CancellationToken cancellationToken)
    {
        var viewerId = User.GetUserId();
        var targetId = userId.HasValue && !userId.Value.Equals(Guid.Empty) ? userId.Value : viewerId;
        var lists = await _feedService.GetUserListsAsync(targetId, viewerId, cancellationToken).ConfigureAwait(false);
        return lists;
    }

    [HttpPost("Lists")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CustomListDto>> CreateList(
        [FromBody] CreateCustomListRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return BadRequest("Título da lista é obrigatório.");
        }

        var userId = User.GetUserId();
        var created = await _feedService.CreateListAsync(userId, request, cancellationToken).ConfigureAwait(false);
        return created;
    }

    [HttpPost("Lists/{listId:guid}/Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CustomListDto>> AddItemToList(
        [FromRoute] Guid listId,
        [FromBody] AddCustomListItemRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var updated = await _feedService.AddItemToListAsync(listId, userId, request, cancellationToken).ConfigureAwait(false);
        if (updated is null)
        {
            return NotFound();
        }

        return updated;
    }

    [HttpDelete("Lists/{listId:guid}/Items/{mediaType}/{tmdbId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> RemoveItemFromList(
        [FromRoute] Guid listId,
        [FromRoute] string mediaType,
        [FromRoute] int tmdbId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var removed = await _feedService.RemoveItemFromListAsync(listId, userId, tmdbId, mediaType, cancellationToken).ConfigureAwait(false);
        if (!removed)
        {
            return NotFound();
        }

        return NoContent();
    }

    [HttpDelete("Lists/{listId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteList(
        [FromRoute] Guid listId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var deleted = await _feedService.DeleteListAsync(listId, userId, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            return NotFound();
        }

        return NoContent();
    }
}
