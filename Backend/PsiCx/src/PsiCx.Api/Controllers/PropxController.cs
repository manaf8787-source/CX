using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

/// <summary>
/// PropX Property Management (spec PropX-Maintenance-CX-Integration-Backend-Spec.md). The webhook takes no session: the HMAC-SHA256
/// signature of the raw body with the shared secret is the proof (header X-PropX-Signature, "sha256=&lt;hex&gt;") [Proposed header name].
/// </summary>
[ApiController]
[Route("api/v1/integrations/propx")]
public sealed class PropxController(PropxService propx, ICurrentUser me) : ControllerBase
{
    public const string SignatureHeader = "X-PropX-Signature";

    [HttpPost("events")]
    [RequestSizeLimit(1_000_000)]
    public async Task<IActionResult> Events(CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms, ct);
        var r = await propx.IngestAsync(ms.ToArray(), Request.Headers[SignatureHeader].FirstOrDefault(), ct);
        return this.ToActionResult(r);
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct) => this.ToActionResult(await propx.StatusAsync(me.Actor, ct));

    /// <summary>Sends what is due now (the worker does it every 5 minutes); the CX manager can run it to check.</summary>
    [HttpPost("dispatch")]
    public async Task<IActionResult> Dispatch(CancellationToken ct)
    {
        if (me.Actor is null) return Unauthorized();
        if (me.Actor.Role != RoleId.Cxmgr) return Forbid();
        return Ok(new { sent = await propx.DispatchAsync(ct) });
    }

    public sealed record AnswerRequest(List<PropxAnswer> Answers);

    [HttpPost("surveys/{id}/answers")]
    public async Task<IActionResult> Answer(string id, [FromBody] AnswerRequest b, CancellationToken ct) =>
        this.ToActionResult(await propx.AnswerAsync(me.Actor, id, b.Answers ?? [], ct));
}

/// <summary>The maintenance reads built from PropX (spec 10): KPIs, one request, the journey, survey results, alerts.</summary>
[ApiController]
[Route("api/v1/maintenance")]
public sealed class MaintenanceController(PropxService propx, ICurrentUser me) : ControllerBase
{
    [HttpGet("kpis")]
    public async Task<IActionResult> Kpis([FromQuery] EnvId? env, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? priority,
        [FromQuery] string? vendor, [FromQuery] string? pm, CancellationToken ct) =>
        this.ToActionResult(await propx.KpisAsync(me.Actor, new PropxService.KpiFilter(env, from, to, priority, vendor, pm), ct));

    [HttpGet("requests/{reference}")]
    public async Task<IActionResult> RequestOne(string reference, CancellationToken ct) => this.ToActionResult(await propx.RequestAsync(me.Actor, reference, ct));

    [HttpGet("journey")]
    public async Task<IActionResult> Journey([FromQuery] EnvId? env, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct) =>
        this.ToActionResult(await propx.JourneyAsync(me.Actor, env, from, to, ct));

    [HttpGet("surveys")]
    public async Task<IActionResult> Surveys([FromQuery] EnvId? env, [FromQuery] string? code, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct) =>
        this.ToActionResult(await propx.SurveysAsync(me.Actor, env, code, from, to, ct));

    [HttpGet("alerts")]
    public async Task<IActionResult> Alerts([FromQuery] EnvId? env, [FromQuery] string? type, CancellationToken ct) =>
        this.ToActionResult(await propx.AlertsAsync(me.Actor, env, type, ct));
}

/// <summary>Sends the PropX surveys that are due, every 5 minutes (only between 09:00 and 21:00 Gulf time anything goes out).</summary>
public sealed class PropxDispatchWorker(PropxService propx, ILogger<PropxDispatchWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await propx.DispatchAsync(stoppingToken); }
            catch (Exception x) when (x is not OperationCanceledException) { log.LogError(x, "PropX dispatch failed"); }
        }
    }
}
