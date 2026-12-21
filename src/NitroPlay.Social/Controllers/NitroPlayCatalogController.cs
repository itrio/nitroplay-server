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
public sealed class NitroPlayCatalogController : BaseJellyfinApiController
{
    private readonly TmdbService _tmdbService;

    public NitroPlayCatalogController(TmdbService tmdbService)
    {
        _tmdbService = tmdbService;
    }

    [HttpGet("Status")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<NitroPlayStatusDto> GetStatus()
    {
        return new NitroPlayStatusDto();
    }

    [HttpGet("Discover")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<DiscoverHomeDto>> GetDiscover(CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var home = await _tmdbService.GetDiscoverHomeAsync(userId, cancellationToken).ConfigureAwait(false);
        return home;
    }

    [HttpGet("Search")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<MediaSummaryDto>>> Search(
        [FromQuery] string query,
        [FromQuery] string? mediaType,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var results = await _tmdbService.SearchAsync(query, mediaType, userId, cancellationToken).ConfigureAwait(false);
        return results;
    }

    [HttpGet("Catalog/{mediaType}/{tmdbId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CatalogDetailDto>> GetCatalogDetail(
        [FromRoute] string mediaType,
        [FromRoute] int tmdbId,
        CancellationToken cancellationToken)
    {
        if (tmdbId <= 0)
        {
            return BadRequest("TmdbId inválido.");
        }

        var userId = User.GetUserId();
        var detail = await _tmdbService.GetDetailAsync(tmdbId, mediaType, userId, cancellationToken).ConfigureAwait(false);
        if (detail is null)
        {
            return NotFound();
        }

        return detail;
    }

    [HttpGet("LibraryItem/{itemId:guid}/Social")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CatalogDetailDto>> GetLibraryItemSocial(
        [FromRoute] Guid itemId,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var detail = await _tmdbService.GetDetailByJellyfinItemAsync(itemId, userId, cancellationToken).ConfigureAwait(false);
        if (detail is null)
        {
            return NotFound();
        }

        return detail;
    }
}
