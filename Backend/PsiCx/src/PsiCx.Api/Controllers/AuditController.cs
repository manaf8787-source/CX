using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

[ApiController]
[Route("api/v1/audit")]
public sealed class AuditController(AuditService audit, ExportGate exports, ICurrentUser me) : ControllerBase
{
    /// <summary>The audit log, newest first. The super admin only.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? userId, [FromQuery] AuditKind? kind, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] int skip = 0, [FromQuery] int take = 100, CancellationToken ct = default) =>
        this.ToActionResult(await audit.QueryAsync(me.Actor, new AuditQuery(userId, kind, from, to, skip, take), ct));

    public sealed record PageOpenedRequest(Bi Detail, string Path);

    /// <summary>The browser reports a page view. It is the only kind a client may write; every other kind is written by the server when it happens.</summary>
    [HttpPost("page-opened")]
    public async Task<IActionResult> PageOpened([FromBody] PageOpenedRequest body, CancellationToken ct)
    {
        if (me.Actor is null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(body.Path) || body.Path.Length > 300 || body.Detail is null) return BadRequest();
        await audit.RecordAsync(me.Actor, AuditKind.PageOpened, body.Detail, body.Path, ct);
        return NoContent();
    }

    /// <summary>
    /// 29 Nov (owner): a workflow step on data kept as a collection (a mystery shopper case checked, decided, referred to HR,
    /// escalated, marked done, closed; evidence opened). The server cannot read the step from the saved list, so the browser
    /// names it; the server stamps who and when [Proposed]. Each step moves to the server when its screen moves to its engine.
    /// </summary>
    [HttpPost("action")]
    public async Task<IActionResult> Action([FromBody] PageOpenedRequest body, CancellationToken ct)
    {
        if (me.Actor is null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(body.Path) || body.Path.Length > 300 || body.Detail is null) return BadRequest();
        if ((body.Detail.En?.Length ?? 0) > 600 || (body.Detail.Ar?.Length ?? 0) > 600) return BadRequest();
        await audit.RecordAsync(me.Actor, AuditKind.Action, body.Detail, body.Path, ct);
        return NoContent();
    }

    /// <summary>
    /// The browser asks before it builds an export of a page (a CSV): 30 Nov, the server checks the person's export permission in the
    /// directory and writes the export to the audit log; 403 when the person does not hold it (the browser then builds nothing). Exports
    /// made by the server (the HR lists, the employee survey answers) check and log by themselves.
    /// </summary>
    [HttpPost("exported")]
    public async Task<IActionResult> Exported([FromBody] PageOpenedRequest body, CancellationToken ct)
    {
        var r = await exports.RecordAsync(me.Actor, body?.Detail, body?.Path, ct);
        return r.IsOk ? NoContent() : this.ToActionResult(r);
    }
}
