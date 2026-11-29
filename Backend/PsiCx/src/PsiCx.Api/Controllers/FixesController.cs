using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

/// <summary>Corrective actions (CA-n): propose, decide, done, the 60-day verdict and decision 3.</summary>
[ApiController]
[Route("api/v1/fixes")]
public sealed class FixesController(FixService fixes, ICurrentUser me) : ControllerBase
{
    public sealed record ProposeRequest(FixKind Kind, string Owner, ProductId Product, Bi Title, string? PatternId, EnvId? EnvId, FixFromInsight? FromInsight = null, Bi? ProposedBy = null);
    public sealed record InvestigateFirstRequest(string? Environment, string? Reason);
    public sealed record ImportRequest(List<CorrectiveAction> Fixes, List<Investigation> Investigations);
    public sealed record DecideRequest(FixDecision Decision, string? Reason, string? NewOwner);
    public sealed record DoneRequest(string Note, DateOnly DoneOn, string? Evidence);
    public sealed record VerdictRequest(FixVerdict Verdict);
    public sealed record InvestigateRequest(string? Environment);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] EnvId? env, CancellationToken ct) => this.ToActionResult(await fixes.ListAsync(me.Actor, env, ct));

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(string id, CancellationToken ct) => this.ToActionResult(await fixes.GetAsync(me.Actor, id, ct));

    [HttpPost]
    public async Task<IActionResult> Propose([FromBody] ProposeRequest b, CancellationToken ct) =>
        this.ToActionResult(await fixes.ProposeAsync(me.Actor, new ProposeFix(b.Kind, b.Owner, b.Product, b.Title, b.PatternId, b.EnvId, b.FromInsight, b.ProposedBy), ct));

    /// <summary>One-time move of existing fixes and investigations into the engine (the CX manager or the Super admin, empty engine only).</summary>
    [HttpPost("import")]
    [RequestSizeLimit(16_000_000)]
    public async Task<IActionResult> Import([FromBody] ImportRequest b, CancellationToken ct) =>
        this.ToActionResult(await fixes.ImportAsync(me.Actor, b.Fixes ?? [], b.Investigations ?? [], ct));

    [HttpPost("{id}/decision")]
    public async Task<IActionResult> Decide(string id, [FromBody] DecideRequest b, CancellationToken ct) =>
        this.ToActionResult(await fixes.DecideAsync(me.Actor, id, b.Decision, b.Reason, b.NewOwner, ct));

    /// <summary>"Investigate first": flags the fix and opens 5 interviews on its pattern. Returns the fix and the investigation.</summary>
    [HttpPost("{id}/investigate-first")]
    public async Task<IActionResult> InvestigateFirst(string id, [FromBody] InvestigateFirstRequest? b, CancellationToken ct)
    {
        var (fix, inv) = await fixes.SendToInvestigationAsync(me.Actor, id, b?.Environment, b?.Reason, ct);
        return fix.IsOk ? Ok(new { fix = fix.Value, investigation = inv }) : this.ToActionResult(fix);
    }

    [HttpPost("{id}/start")]
    public async Task<IActionResult> Start(string id, CancellationToken ct) => this.ToActionResult(await fixes.StartAsync(me.Actor, id, ct));

    [HttpPost("{id}/done")]
    public async Task<IActionResult> Done(string id, [FromBody] DoneRequest b, CancellationToken ct) =>
        this.ToActionResult(await fixes.MarkDoneAsync(me.Actor, id, b.Note, b.DoneOn, b.Evidence, ct));

    [HttpPost("{id}/verdict")]
    public async Task<IActionResult> Verdict(string id, [FromBody] VerdictRequest b, CancellationToken ct) =>
        this.ToActionResult(await fixes.RecordVerdictAsync(me.Actor, id, b.Verdict, ct));

    [HttpPost("{id}/second-step")]
    public async Task<IActionResult> SecondStep(string id, CancellationToken ct) => this.ToActionResult(await fixes.RequestSecondStepAsync(me.Actor, id, ct));

    [HttpPost("{id}/investigation")]
    public async Task<IActionResult> Investigate(string id, [FromBody] InvestigateRequest b, CancellationToken ct) =>
        this.ToActionResult(await fixes.InvestigateFromFixAsync(me.Actor, id, b.Environment, ct));

    [HttpPost("{id}/accept-as-is")]
    public async Task<IActionResult> Accept(string id, CancellationToken ct) => this.ToActionResult(await fixes.AcceptAsIsAsync(me.Actor, id, ct));
}

[ApiController]
[Route("api/v1/investigations")]
public sealed class InvestigationsController(FixService fixes, ICurrentUser me) : ControllerBase
{
    public sealed record RequestBody(string? PatternId, InvestigationKind Kind, int? RequestedCount, string? Environment, string? Scenario, string? LookFor, EnvId? EnvId);
    public sealed record ReturnBody(string ResultSummary);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => this.ToActionResult(await fixes.InvestigationsAsync(me.Actor, ct));

    [HttpPost]
    public async Task<IActionResult> Request([FromBody] RequestBody b, CancellationToken ct) =>
        this.ToActionResult(await fixes.RequestInvestigationAsync(me.Actor, new RequestInvestigation(b.PatternId, b.Kind, b.RequestedCount, b.Environment, b.Scenario, b.LookFor, b.EnvId), ct));

    /// <summary>Records the result; when the pattern has no fix, Agent 5 proposes one (proposedFixId on the answer).</summary>
    [HttpPost("{id}/return")]
    public async Task<IActionResult> Return(string id, [FromBody] ReturnBody b, CancellationToken ct) =>
        this.ToActionResult(await fixes.ReturnInvestigationAsync(me.Actor, id, b.ResultSummary ?? "", ct));
}
