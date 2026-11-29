using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

public sealed record SetActiveBody(bool Active);

/// <summary>
/// HR performance from Odoo and the adjustable HR SLAs (29 Nov). Open to the HR director, the Super admin and the Admin only; every call also applies the environment scope.
/// </summary>
[ApiController]
[Route("api/v1/hr")]
public sealed class HrController(HrDirectoryService hr, HrSlaService sla, HrSyncService sync, HrKpiUploadService uploads, ICurrentUser me) : ControllerBase
{
    [HttpGet("employees")]
    public async Task<IActionResult> Employees([FromQuery] EnvId? env, [FromQuery] int? department, [FromQuery] bool? customerFacing, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int size = 50, CancellationToken ct = default) =>
        this.ToActionResult(await hr.EmployeesAsync(me.Actor, env, department, customerFacing, status, page, size, ct));

    [HttpGet("employees/{employeeRef}/profile")]
    public async Task<IActionResult> Profile(string employeeRef, [FromQuery] EnvId? env, CancellationToken ct) => this.ToActionResult(await hr.ProfileAsync(me.Actor, employeeRef, env, ct));

    [HttpGet("kpis")]
    public async Task<IActionResult> Kpis([FromQuery] int? job, [FromQuery] HrKpiType? type, [FromQuery] EnvId? env, [FromQuery] string? period, CancellationToken ct) =>
        this.ToActionResult(await hr.KpisAsync(me.Actor, job, type, env, period, ct));

    [HttpGet("personas")]
    public async Task<IActionResult> Personas([FromQuery] EnvId? env, [FromQuery] bool? customerFacing, [FromQuery] int? department, CancellationToken ct) =>
        this.ToActionResult(await hr.PersonasAsync(me.Actor, env, customerFacing, department, ct));

    [HttpGet("appraisal-cycles")]
    public async Task<IActionResult> Cycles(CancellationToken ct) => this.ToActionResult(await hr.CyclesAsync(me.Actor, ct));

    [HttpGet("appraisals")]
    public async Task<IActionResult> Appraisals([FromQuery] string? cycle, [FromQuery] EnvId? env, CancellationToken ct) => this.ToActionResult(await hr.AppraisalsAsync(me.Actor, cycle, env, ct));

    [HttpGet("lifecycle")]
    public async Task<IActionResult> Lifecycle([FromQuery] LifecycleKind? kind, [FromQuery] EnvId? env, CancellationToken ct) => this.ToActionResult(await hr.LifecycleAsync(me.Actor, kind, env, ct));

    [HttpGet("sync-status")]
    public async Task<IActionResult> SyncStatus(CancellationToken ct) => this.ToActionResult(await hr.SyncStatusAsync(me.Actor, ct));

    /// <summary>One batch from the Odoo sync (every list optional). The same people who open the page post it until the integration has its own credential.</summary>
    [HttpPost("sync")]
    public async Task<IActionResult> Sync([FromBody] HrSyncBatch batch, CancellationToken ct) => this.ToActionResult(await sync.IngestAsync(me.Actor, batch, ct));

    [HttpGet("kpi-uploads")]
    public async Task<IActionResult> UploadList(CancellationToken ct) => this.ToActionResult(await uploads.ListAsync(me.Actor, ct));

    [HttpPost("kpi-uploads")]
    [RequestSizeLimit(HrKpiUploadService.MaxBytes + 4096)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken ct)
    {
        await using var s = file.OpenReadStream();
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms, ct);
        return this.ToActionResult(await uploads.UploadAsync(me.Actor, file.FileName, ms.ToArray(), ct));
    }

    [HttpGet("sla/rules")]
    public async Task<IActionResult> Rules(CancellationToken ct) => this.ToActionResult(await sla.RulesAsync(me.Actor, ct));

    [HttpPost("sla/rules")]
    public async Task<IActionResult> AddRule([FromBody] HrSlaRuleInput body, CancellationToken ct) => this.ToActionResult(await sla.CreateAsync(me.Actor, body, ct));

    [HttpPut("sla/rules/{id}")]
    public async Task<IActionResult> EditRule(string id, [FromBody] HrSlaRuleInput body, CancellationToken ct) => this.ToActionResult(await sla.UpdateAsync(me.Actor, id, body, ct));

    [HttpPatch("sla/rules/{id}/active")]
    public async Task<IActionResult> Switch(string id, [FromBody] SetActiveBody body, CancellationToken ct) => this.ToActionResult(await sla.SetActiveAsync(me.Actor, id, body.Active, ct));

    [HttpGet("sla/summary")]
    public async Task<IActionResult> Summary([FromQuery] EnvId? env, [FromQuery] SlaArea? area, [FromQuery] DateTimeOffset? since, CancellationToken ct) =>
        this.ToActionResult(await sla.SummaryAsync(me.Actor, env, area, since, ct));

    [HttpGet("sla/rules/{id}/attention")]
    public async Task<IActionResult> Attention(string id, [FromQuery] EnvId? env, [FromQuery] DateTimeOffset? since, CancellationToken ct) =>
        this.ToActionResult(await sla.AttentionAsync(me.Actor, id, env, since, ct));

    [HttpGet("sla/events")]
    public IActionResult Events() => this.ToActionResult(sla.Events(me.Actor));
}
