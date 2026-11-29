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
public sealed class HrController(HrDirectoryService hr, HrSlaService sla, HrSyncService sync, HrExportService export, ICurrentUser me) : ControllerBase
{
    /// <summary>Name, email and mobile come back for the three roles that open the page. q searches reference, name, email, department, division or job; a phone number matches on 3 or more digits.</summary>
    [HttpGet("employees")]
    public async Task<IActionResult> Employees([FromQuery] EnvId? env, [FromQuery] string? q, [FromQuery] int? division, [FromQuery] int? department, [FromQuery] bool? customerFacing,
        [FromQuery] string? persona, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int size = 50, CancellationToken ct = default) =>
        this.ToActionResult(await hr.EmployeesAsync(me.Actor, new HrEmployeeQuery(env, q, division, department, customerFacing, persona, status), page, size, ct));

    /// <summary>CSV of the same list and filters. Needs the export permission; written to the audit log.</summary>
    [HttpGet("employees/export")]
    public async Task<IActionResult> Export([FromQuery] EnvId? env, [FromQuery] string? q, [FromQuery] int? division, [FromQuery] int? department, [FromQuery] bool? customerFacing,
        [FromQuery] string? persona, [FromQuery] string? status, CancellationToken ct = default)
    {
        var r = await export.ExportAsync(me.Actor, new HrEmployeeQuery(env, q, division, department, customerFacing, persona, status), ct);
        if (!r.IsOk) return this.ToActionResult(r);
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(r.Value!.Csv)).ToArray(), "text/csv; charset=utf-8", r.Value.FileName);
    }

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

    [HttpGet("kpi-sources")]
    public async Task<IActionResult> KpiSources([FromQuery] EnvId? env, CancellationToken ct) => this.ToActionResult(await hr.KpiSourcesAsync(me.Actor, env, ct));

    [HttpGet("crm-links")]
    public async Task<IActionResult> CrmLinks([FromQuery] EnvId? env, CancellationToken ct) => this.ToActionResult(await hr.CrmLinksAsync(me.Actor, env, ct));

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
