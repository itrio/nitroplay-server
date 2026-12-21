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
public sealed class NitroPlayImportController : BaseJellyfinApiController
{
    private readonly TraktImportService _traktImportService;

    public NitroPlayImportController(TraktImportService traktImportService)
    {
        _traktImportService = traktImportService;
    }

    [HttpPost("Import/Trakt")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<TraktImportResultDto>> ImportTrakt(
        [FromBody] TraktImportRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var result = await _traktImportService.ImportAsync(userId, request, cancellationToken).ConfigureAwait(false);
        return result;
    }
}
