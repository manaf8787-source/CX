using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

/// <summary>Employee surveys (Survey-Contact-Policy-Backend-Spec.md part B, section B6).</summary>
[ApiController]
[Route("api/v1/hr/surveys")]
public sealed class HrSurveysController(HrSurveyService surveys, ICurrentUser me) : ControllerBase
{
    public sealed record LaunchRequest(bool ConfirmOverCap = false);
    public sealed record RespondRequest(string Token, Dictionary<string, JsonElement> Answers, HrSurveyChannel Channel = HrSurveyChannel.Email);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] HrSurveyStatus? status, CancellationToken ct) => this.ToActionResult(await surveys.ListAsync(me.Actor, status, ct));

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(string id, CancellationToken ct) => this.ToActionResult(await surveys.GetAsync(me.Actor, id, ct));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] HrSurveyInput b, [FromQuery] string? id, CancellationToken ct) => this.ToActionResult(await surveys.CreateAsync(me.Actor, b, id, ct));

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] HrSurveyInput b, CancellationToken ct) => this.ToActionResult(await surveys.UpdateAsync(me.Actor, id, b, ct));

    /// <summary>The tokens are in the answer once (for the QR page and the senders) and never stored.</summary>
    [HttpPost("{id}/launch")]
    public async Task<IActionResult> Launch(string id, [FromBody] LaunchRequest? b, CancellationToken ct) => this.ToActionResult(await surveys.LaunchAsync(me.Actor, id, b?.ConfirmOverCap ?? false, ct));

    [HttpPost("{id}/close")]
    public async Task<IActionResult> Close(string id, CancellationToken ct) => this.ToActionResult(await surveys.CloseAsync(me.Actor, id, ct));

    [HttpPost("{id}/copy")]
    public async Task<IActionResult> Copy(string id, CancellationToken ct) => this.ToActionResult(await surveys.CopyAsync(me.Actor, id, ct));

    [HttpGet("{id}/results")]
    public async Task<IActionResult> Results(string id, [FromQuery] EnvId? env, [FromQuery] string? department, CancellationToken ct) =>
        this.ToActionResult(await surveys.ResultsAsync(me.Actor, id, env, department, ct));

    [HttpGet("{id}/export")]
    public async Task<IActionResult> Export(string id, CancellationToken ct)
    {
        var r = await surveys.ExportAsync(me.Actor, id, ct);
        return r.IsOk ? File(System.Text.Encoding.UTF8.GetBytes(r.Value!), "text/csv", $"{id}.csv") : this.ToActionResult(r);
    }

    /// <summary>The employee's side: no sign-in, the personal token decides (Odoo Links identity joins after Mahmoud confirms its API).</summary>
    [HttpGet("{id}/definition")]
    public async Task<IActionResult> Definition(string id, [FromQuery] string token, CancellationToken ct)
    {
        var r = await surveys.DefinitionAsync(token, ct);
        if (r.IsOk && r.Value!.SurveyId != id) return StatusCode(403, new ProblemDetails { Status = 403, Title = "This link is not valid for you." });
        return this.ToActionResult(r);
    }

    [HttpPost("{id}/responses")]
    public async Task<IActionResult> Respond(string id, [FromBody] RespondRequest b, CancellationToken ct)
    {
        var def = await surveys.DefinitionAsync(b.Token, ct);
        if (def.IsOk && def.Value!.SurveyId != id) return StatusCode(403, new ProblemDetails { Status = 403, Title = "This link is not valid for you." });
        return this.ToActionResult(await surveys.RespondAsync(b.Token, b.Answers ?? [], b.Channel, ct));
    }
}

public sealed class HrSurveyWorker(HrSurveyService surveys, ILogger<HrSurveyWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await surveys.RunDueAsync(stoppingToken); }
            catch (Exception x) when (x is not OperationCanceledException) { log.LogError(x, "Employee survey run failed"); }
        }
    }
}
