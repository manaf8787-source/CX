using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

/// <summary>Mystery shopper cases (29 Nov): the evidence check, the owner's decisions, HR referrals, L&amp;D plans, done with a comment, closing.</summary>
[ApiController]
[Route("api/v1/ms/cases")]
public sealed class ShopperCasesController(ShopperCaseService cases, ICurrentUser me) : ControllerBase
{
    public sealed record ReviewRequest(bool Approve, string? Note, string? By);
    public sealed record DecideRequest(ShopperDecision Decision, string? Note, string? PlannedFor, ShopperDelivery? DeliveredBy, bool ToHr = false, string? By = null);
    public sealed record DoneRequest(string? Note, string? By);
    public sealed record LdRequest(string? Date, string? Note, string? By);
    public sealed record StatusRequest(ShopperCaseStatus Status);
    public sealed record ImportRequest(List<ShopperCase> Cases);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => this.ToActionResult(await cases.ListAsync(me.Actor, ct));

    [HttpPost("{id}/review")]
    public async Task<IActionResult> Review(string id, [FromBody] ReviewRequest b, CancellationToken ct) =>
        this.ToActionResult(await cases.ReviewAsync(me.Actor, id, b.Approve, b.Note, b.By, ct));

    [HttpPost("{id}/actions/{n:int}/decision")]
    public async Task<IActionResult> Decide(string id, int n, [FromBody] DecideRequest b, CancellationToken ct) =>
        this.ToActionResult(await cases.DecideAsync(me.Actor, id, n, new ShopperDecide(b.Decision, b.Note, b.PlannedFor, b.DeliveredBy, b.ToHr, b.By), ct));

    [HttpPost("{id}/actions/{n:int}/done")]
    public async Task<IActionResult> Done(string id, int n, [FromBody] DoneRequest b, CancellationToken ct) =>
        this.ToActionResult(await cases.MarkDoneAsync(me.Actor, id, n, b.Note, b.By, ct));

    [HttpPost("{id}/actions/{n:int}/ld-plan")]
    public async Task<IActionResult> PlanLd(string id, int n, [FromBody] LdRequest b, CancellationToken ct) =>
        this.ToActionResult(await cases.ScheduleLdAsync(me.Actor, id, n, b.Date, b.Note, b.By, ct));

    // ---- 30 Nov: the proposed actions while the case is with the CX side (refused with 409 once it is with its owner) ----
    [HttpPost("{id}/actions")]
    public async Task<IActionResult> AddAction(string id, [FromBody] ShopperActionInput b, CancellationToken ct) =>
        this.ToActionResult(await cases.AddActionAsync(me.Actor, id, b, ct));

    [HttpPut("{id}/actions/{n:int}")]
    public async Task<IActionResult> EditAction(string id, int n, [FromBody] ShopperActionInput b, CancellationToken ct) =>
        this.ToActionResult(await cases.EditActionAsync(me.Actor, id, n, b, ct));

    [HttpDelete("{id}/actions/{n:int}")]
    public async Task<IActionResult> RemoveAction(string id, int n, CancellationToken ct) =>
        this.ToActionResult(await cases.RemoveActionAsync(me.Actor, id, n, ct));

    /// <summary>With the CX manager's review switched off, a CX team member confirms the actions before the owner sees the case [Proposed].</summary>
    [HttpPost("{id}/actions/confirm")]
    public async Task<IActionResult> ConfirmActions(string id, CancellationToken ct) =>
        this.ToActionResult(await cases.ConfirmActionsAsync(me.Actor, id, ct));

    [HttpPost("{id}/status")]
    public async Task<IActionResult> Status(string id, [FromBody] StatusRequest b, CancellationToken ct) =>
        this.ToActionResult(await cases.SetStatusAsync(me.Actor, id, b.Status, ct));

    /// <summary>One time: the cases the screens kept as the collection "shopper-cases", ids and history kept.</summary>
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] ImportRequest b, CancellationToken ct)
    {
        var r = await cases.ImportAsync(me.Actor, b.Cases ?? [], ct);
        return r.IsOk ? Ok(new { imported = r.Value }) : this.ToActionResult(r);
    }
}
