using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;

namespace PsiCx.Api.Controllers;

/// <summary>
/// The screens' data that has no engine yet, read and saved whole (see CollectionAccess for the list and who may do what).
/// GET /collections returns everything this person may read in one call: the portal loads it once when it opens.
/// </summary>
[ApiController]
[Route("api/v1/collections")]
public sealed class CollectionsController(CollectionService collections, ICurrentUser me) : ControllerBase
{
    /// <summary>The value to save, and the version you loaded (0 when the collection was empty).</summary>
    public sealed record SaveRequest(JsonElement Value, long ExpectedVersion);

    [HttpGet]
    public async Task<IActionResult> All(CancellationToken ct) => this.ToActionResult(await collections.AllAsync(me.Actor, ct));

    [HttpGet("{name}")]
    public async Task<IActionResult> Get(string name, CancellationToken ct) => this.ToActionResult(await collections.GetAsync(me.Actor, name, ct));

    [HttpPut("{name}")]
    [RequestSizeLimit(CollectionService.MaxJsonBytes + 65_536)]
    public async Task<IActionResult> Save(string name, [FromBody] SaveRequest b, CancellationToken ct) =>
        this.ToActionResult(await collections.SaveAsync(me.Actor, name, b.Value, b.ExpectedVersion, ct));
}
