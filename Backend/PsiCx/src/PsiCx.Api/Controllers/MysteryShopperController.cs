using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

/// <summary>
/// Mystery shopper: checklist builder, scenarios, delivery and the shopper's tasks (29 Nov). Every CX-side endpoint checks the per-person access (403 without it);
/// the token routes need no sign-in and are bound to one task; My tasks are the signed-in shopper's own.
/// </summary>
[ApiController]
[Route("api/v1/ms")]
public sealed class MysteryShopperController(MsChecklistService checklists, MsScenarioService scenarios, MsAssignmentService tasks, ICurrentUser me) : ControllerBase
{
    public sealed record NoteRequest(string? Note);

    // ---- checklists ----
    [HttpGet("checklists")]
    public async Task<IActionResult> List([FromQuery] MsStatus? status, [FromQuery] string? familyId, CancellationToken ct) => this.ToActionResult(await checklists.ListAsync(me.Actor, status, familyId, ct));

    [HttpGet("checklists/{id}")]
    public async Task<IActionResult> Get(string id, CancellationToken ct) => this.ToActionResult(await checklists.GetAsync(me.Actor, id, ct));

    [HttpPost("checklists")]
    public async Task<IActionResult> Create([FromBody] MsChecklistInput b, [FromQuery] string? id, CancellationToken ct) => this.ToActionResult(await checklists.CreateAsync(me.Actor, b, ct, id));

    /// <summary>29 Nov: a draft or a checklist sent back.</summary>
    [HttpDelete("checklists/{id}")]
    public async Task<IActionResult> DeleteDraft(string id, CancellationToken ct)
    {
        var r = await checklists.DeleteDraftAsync(me.Actor, id, ct);
        return r.IsOk ? NoContent() : this.ToActionResult(r);
    }

    [HttpPut("checklists/{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] MsChecklistInput b, CancellationToken ct) => this.ToActionResult(await checklists.UpdateAsync(me.Actor, id, b, ct));

    [HttpPost("checklists/{id}/submit")]
    public async Task<IActionResult> Submit(string id, CancellationToken ct) => this.ToActionResult(await checklists.SubmitAsync(me.Actor, id, ct));

    [HttpPost("checklists/{id}/publish")]
    public async Task<IActionResult> Publish(string id, CancellationToken ct) => this.ToActionResult(await checklists.PublishAsync(me.Actor, id, ct));

    [HttpPost("checklists/{id}/send-back")]
    public async Task<IActionResult> SendBack(string id, [FromBody] NoteRequest b, CancellationToken ct) => this.ToActionResult(await checklists.SendBackAsync(me.Actor, id, b.Note, ct));

    [HttpPost("checklists/{id}/new-version")]
    public async Task<IActionResult> NewVersion(string id, [FromQuery] string? newId, CancellationToken ct) => this.ToActionResult(await checklists.NewVersionAsync(me.Actor, id, ct, newId));

    [HttpPost("checklists/copy-from/{sourceId}")]
    public async Task<IActionResult> Copy(string sourceId, CancellationToken ct) => this.ToActionResult(await checklists.CopyFromAsync(me.Actor, sourceId, ct));

    /// <summary>The delivery modes a published checklist can use (the in-chat WhatsApp Flow is left out when it allows audio).</summary>
    [HttpGet("checklists/{id}/deliveries")]
    public async Task<IActionResult> Deliveries(string id, CancellationToken ct)
    {
        var r = await checklists.GetAsync(me.Actor, id, ct);
        return this.ToActionResult(r.IsOk ? ServiceResult<IReadOnlyList<MsDelivery>>.Ok(MsAssignmentService.Available(r.Value!)) : ServiceResult<IReadOnlyList<MsDelivery>>.Fail(r.Error!.Value, r.Message!));
    }

    // ---- scenarios ----
    [HttpGet("scenarios")]
    public async Task<IActionResult> Scenarios([FromQuery] MsStatus? status, [FromQuery] MsChannel? channel, CancellationToken ct) => this.ToActionResult(await scenarios.ListAsync(me.Actor, status, channel, ct));

    [HttpGet("scenarios/{id}")]
    public async Task<IActionResult> GetScenario(string id, CancellationToken ct) => this.ToActionResult(await scenarios.GetAsync(me.Actor, id, ct));

    [HttpPost("scenarios")]
    public async Task<IActionResult> CreateScenario([FromBody] MsScenarioInput b, [FromQuery] string? id, CancellationToken ct) => this.ToActionResult(await scenarios.CreateAsync(me.Actor, b, ct, id));

    [HttpPut("scenarios/{id}")]
    public async Task<IActionResult> UpdateScenario(string id, [FromBody] MsScenarioInput b, CancellationToken ct) => this.ToActionResult(await scenarios.UpdateAsync(me.Actor, id, b, ct));

    [HttpPost("scenarios/{id}/submit")]
    public async Task<IActionResult> SubmitScenario(string id, CancellationToken ct) => this.ToActionResult(await scenarios.SubmitAsync(me.Actor, id, ct));

    [HttpPost("scenarios/{id}/publish")]
    public async Task<IActionResult> PublishScenario(string id, CancellationToken ct) => this.ToActionResult(await scenarios.PublishAsync(me.Actor, id, ct));

    [HttpPost("scenarios/{id}/send-back")]
    public async Task<IActionResult> SendBackScenario(string id, [FromBody] NoteRequest b, CancellationToken ct) => this.ToActionResult(await scenarios.SendBackAsync(me.Actor, id, b.Note, ct));

    [HttpPost("scenarios/copy-from/{sourceId}")]
    public async Task<IActionResult> CopyScenario(string sourceId, CancellationToken ct) => this.ToActionResult(await scenarios.CopyFromAsync(me.Actor, sourceId, ct));

    // ---- distribution (CX side) ----
    [HttpPost("assignments")]
    public async Task<IActionResult> Distribute([FromBody] MsDistribute b, CancellationToken ct) => this.ToActionResult(await tasks.DistributeAsync(me.Actor, b, ct));

    /// <summary>30 Nov: each row carries its place (envId, product, branchId) and the branch name; ?envId= narrows to one environment [Proposed].</summary>
    [HttpGet("assignments")]
    public async Task<IActionResult> Assignments([FromQuery] MsAssignmentStatus? status, [FromQuery] string? envId, CancellationToken ct) => this.ToActionResult(await tasks.ListAsync(me.Actor, status, ct, envId));

    public sealed record ReviewRequest(bool Approve, string? Note);

    /// <summary>30 Nov: the CX side approves a submitted visit, or returns it to the shopper with a note (a link delivery gets a new link).</summary>
    [HttpPost("assignments/{id}/review")]
    public async Task<IActionResult> ReviewAssignment(string id, [FromBody] ReviewRequest b, CancellationToken ct) => this.ToActionResult(await tasks.ReviewAsync(me.Actor, id, b.Approve, b.Note, ct));

    /// <summary>30 Nov: the shoppers a visit can go to (active portal users with the Shopper role) and their record.</summary>
    [HttpGet("shoppers")]
    public async Task<IActionResult> Shoppers(CancellationToken ct) => this.ToActionResult(await tasks.ShoppersAsync(me.Actor, ct));

    /// <summary>One time: the rows the screens kept as the collection ms-assignments, ids kept; the report lists the rows without an environment.</summary>
    [HttpPost("assignments/import")]
    public async Task<IActionResult> ImportAssignments([FromBody] List<MsAssignmentImportRow> rows, CancellationToken ct) => this.ToActionResult(await tasks.ImportAsync(me.Actor, rows ?? [], ct));

    [HttpGet("assignments/{id}")]
    public async Task<IActionResult> Assignment(string id, CancellationToken ct) => this.ToActionResult(await tasks.DetailAsync(me.Actor, id, ct));

    // ---- the shopper: My tasks (signed in) ----
    [HttpGet("my-tasks")]
    public async Task<IActionResult> Mine(CancellationToken ct) => this.ToActionResult(await tasks.MineAsync(me.Actor, ct));

    [HttpGet("my-tasks/{id}")]
    public async Task<IActionResult> OpenMine(string id, CancellationToken ct) => this.ToActionResult(await tasks.OpenMineAsync(me.Actor, id, ct));

    [HttpPut("my-tasks/{id}/answers")]
    public async Task<IActionResult> SaveMine(string id, [FromBody] Dictionary<string, JsonElement> b, CancellationToken ct) => this.ToActionResult(await tasks.SaveMineAsync(me.Actor, id, b, ct));

    [HttpPost("my-tasks/{id}/submit")]
    public async Task<IActionResult> SubmitMine(string id, CancellationToken ct) => this.ToActionResult(await tasks.SubmitMineAsync(me.Actor, id, ct));

    // ---- the shopper: token link (no sign-in) ----
    [HttpGet("t/{token}")]
    public async Task<IActionResult> OpenToken(string token, CancellationToken ct) => this.ToActionResult(await tasks.OpenByTokenAsync(token, ct));

    [HttpPut("t/{token}/answers")]
    public async Task<IActionResult> SaveToken(string token, [FromBody] Dictionary<string, JsonElement> b, CancellationToken ct) => this.ToActionResult(await tasks.SaveByTokenAsync(token, b, ct));

    [HttpPost("t/{token}/submit")]
    public async Task<IActionResult> SubmitToken(string token, CancellationToken ct) => this.ToActionResult(await tasks.SubmitByTokenAsync(token, ct));
}
