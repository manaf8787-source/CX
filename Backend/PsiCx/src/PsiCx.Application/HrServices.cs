using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

public sealed record HrSlaRuleLine(HrSlaRule Rule, HrSla.Summary Summary);
public sealed record HrSlaSummaryPage(IReadOnlyList<HrSlaRuleLine> Rows, HrSla.Summary Totals);
public sealed record HrSlaAttention(HrSlaRule Rule, IReadOnlyList<HrSlaResult> Records);
public sealed record HrEventGroup(SlaArea? Area, IReadOnlyList<HrEventDef> Events);

/// <summary>The adjustable HR SLAs (spec 3 and 4): rules HR edits in the portal, evaluated on Odoo events. Every add, edit and switch is audited.</summary>
public sealed class HrSlaService(IHrStore store, HrEngine engine, AuditService audit, IClock clock)
{
    private static ServiceResult<T> Bad<T>(IReadOnlyList<string> problems) => ServiceResult<T>.Fail(Failure.Invalid, problems[0], problems);

    public async Task<ServiceResult<IReadOnlyList<HrSlaRule>>> RulesAsync(Actor? actor, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrSlaRule>>(g);
        return ServiceResult<IReadOnlyList<HrSlaRule>>.Ok((await store.RulesAsync(ct)).OrderBy(r => r.Area).ThenBy(r => r.NameEn, StringComparer.Ordinal).ToList());
    }

    public ServiceResult<IReadOnlyList<HrEventGroup>> Events(Actor? actor)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrEventGroup>>(g);
        var groups = HrEventCatalog.All.GroupBy(e => e.Area).Select(x => new HrEventGroup(x.Key, x.ToList())).ToList();
        return ServiceResult<IReadOnlyList<HrEventGroup>>.Ok(groups);
    }

    private static HrSlaRule Build(string id, HrSlaRuleInput i, int version, string by, DateTimeOffset at) => new(
        id, i.NameEn.Trim(), i.NameAr.Trim(), i.Area, i.StartEvent, i.EndEvent, i.Target, i.Unit, i.WarnPct,
        (i.Envs ?? []).Distinct().ToList(), (i.RequestTypes ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct().ToList(), i.Active, by, at, version);

    public async Task<ServiceResult<HrSlaRule>> CreateAsync(Actor? actor, HrSlaRuleInput input, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<HrSlaRule>(g);
        var problems = HrSla.Validate(input);
        if (problems.Count > 0) return Bad<HrSlaRule>(problems);
        var rule = Build("sla-" + Guid.NewGuid().ToString("N")[..8], input, 1, actor!.UserId, clock.UtcNow);
        await store.SaveRuleAsync(rule, ct);
        await engine.ReevaluateAsync(rule.Id, ct);
        await audit.RecordAsync(actor, AuditKind.HrSlaRuleAdded, new Bi($"Added HR SLA rule: {rule.NameEn}", $"إضافة قاعدة SLA للموارد البشرية: {rule.NameAr}"), HrAccess.Page, ct);
        return ServiceResult<HrSlaRule>.Ok(rule);
    }

    public async Task<ServiceResult<HrSlaRule>> UpdateAsync(Actor? actor, string id, HrSlaRuleInput input, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<HrSlaRule>(g);
        var old = await store.GetRuleAsync(id, ct);
        if (old is null) return ServiceResult<HrSlaRule>.Fail(Failure.NotFound, "No such rule.");
        var problems = HrSla.Validate(input);
        if (problems.Count > 0) return Bad<HrSlaRule>(problems);
        var rule = Build(id, input, old.Version + 1, actor!.UserId, clock.UtcNow);
        await store.SaveRuleAsync(rule, ct);
        if (rule.Active) await engine.ReevaluateAsync(id, ct);
        await audit.RecordAsync(actor, AuditKind.HrSlaRuleEdited, new Bi($"Edited HR SLA rule: {rule.NameEn}", $"تعديل قاعدة SLA للموارد البشرية: {rule.NameAr}"), HrAccess.Page, ct);
        return ServiceResult<HrSlaRule>.Ok(rule);
    }

    /// <summary>Switching a rule off keeps its history and takes it out of the totals.</summary>
    public async Task<ServiceResult<HrSlaRule>> SetActiveAsync(Actor? actor, string id, bool active, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<HrSlaRule>(g);
        var old = await store.GetRuleAsync(id, ct);
        if (old is null) return ServiceResult<HrSlaRule>.Fail(Failure.NotFound, "No such rule.");
        if (old.Active == active) return ServiceResult<HrSlaRule>.Ok(old);
        var rule = old with { Active = active, UpdatedBy = actor!.UserId, UpdatedAt = clock.UtcNow };
        await store.SaveRuleAsync(rule, ct);
        if (active) await engine.ReevaluateAsync(id, ct);
        await audit.RecordAsync(actor, AuditKind.HrSlaRuleSwitched, new Bi($"Switched HR SLA rule {(active ? "on" : "off")}: {rule.NameEn}", $"{(active ? "تشغيل" : "إيقاف")} قاعدة SLA: {rule.NameAr}"), HrAccess.Page, ct);
        return ServiceResult<HrSlaRule>.Ok(rule);
    }

    /// <summary>One row per rule. The totals add up the active rules only.</summary>
    public async Task<ServiceResult<HrSlaSummaryPage>> SummaryAsync(Actor? actor, EnvId? env, SlaArea? area, DateTimeOffset? since, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrSlaSummaryPage>(g);
        var results = (await store.ResultsAsync(ct)).Where(r => g.Value.Includes(r.EnvId)).ToList();
        var rows = (await store.RulesAsync(ct)).Where(r => area is null || r.Area == area).OrderBy(r => r.Area).ThenBy(r => r.NameEn, StringComparer.Ordinal)
            .Select(r => new HrSlaRuleLine(r, HrSla.Summarize(r.Id, results.Where(x => x.RuleId == r.Id), since))).ToList();
        var activeIds = rows.Where(r => r.Rule.Active).Select(r => r.Rule.Id).ToHashSet();
        var totals = HrSla.Summarize("all", results.Where(x => activeIds.Contains(x.RuleId)), since);
        return ServiceResult<HrSlaSummaryPage>.Ok(new HrSlaSummaryPage(rows, totals));
    }

    public async Task<ServiceResult<HrSlaAttention>> AttentionAsync(Actor? actor, string id, EnvId? env, DateTimeOffset? since, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrSlaAttention>(g);
        var rule = await store.GetRuleAsync(id, ct);
        if (rule is null) return ServiceResult<HrSlaAttention>.Fail(Failure.NotFound, "No such rule.");
        var mine = (await store.ResultsAsync(ct)).Where(r => r.RuleId == id && g.Value.Includes(r.EnvId));
        return ServiceResult<HrSlaAttention>.Ok(new HrSlaAttention(rule, HrSla.Attention(rule, mine, since)));
    }
}

public sealed record HrStageChange(string RecordId, SlaArea Area, EnvId EnvId, string? Type, string Stage, DateTimeOffset At);

/// <summary>One sync batch from Odoo (changes since the last one by write_date; the first load is 24 months). Every list is optional.</summary>
public sealed record HrSyncBatch(
    IReadOnlyList<HrDepartment>? Departments = null, IReadOnlyList<HrJob>? Jobs = null, IReadOnlyList<HrEmployee>? Employees = null, IReadOnlyList<HrEnvMove>? EnvMoves = null,
    IReadOnlyList<HrKpi>? Kpis = null, IReadOnlyList<HrKpiScore>? Scores = null, IReadOnlyList<HrSkillTarget>? SkillTargets = null, IReadOnlyList<HrEmployeeSkill>? EmployeeSkills = null,
    IReadOnlyList<HrEvent>? Events = null, IReadOnlyList<HrStageChange>? StageChanges = null, IReadOnlyList<HrAppraisalCycle>? Cycles = null, IReadOnlyList<HrAppraisal>? Appraisals = null,
    IReadOnlyList<HrLifecycleCase>? Cases = null, IReadOnlyList<HrLifecycleStep>? Steps = null);

public sealed record HrSyncResult(int Records, int RulesEvaluated, int Personas, IReadOnlyList<string> Problems, IReadOnlyList<string> UnmappedStages);

/// <summary>
/// The Odoo sync: stores the batch, turns stage changes into events through the stage map, computes KPI scores, validates the KPI weights, then runs the SLA rules and
/// the personas. Posted by the HR director or an admin until the integration has its own credential. [Proposed]
/// </summary>
public sealed class HrSyncService(IHrStore store, IHrConfigSource config, HrEngine engine, IClock clock)
{
    public async Task<ServiceResult<HrSyncResult>> IngestAsync(Actor? actor, HrSyncBatch b, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<HrSyncResult>(g);
        foreach (var e in b.Events ?? [])
            if (!HrEventCatalog.Valid(e.Area, e.EventId)) return ServiceResult<HrSyncResult>.Fail(Failure.Invalid, $"'{e.EventId}' is not an event of the {e.Area} area.");
        foreach (var k in b.Kpis ?? [])
            if (k.Weight < 0 || k.Weight > 100) return ServiceResult<HrSyncResult>.Fail(Failure.Invalid, $"KPI {k.Id}: the weight is between 0 and 100.");
        var now = clock.UtcNow;
        var records = 0;
        async Task Log<T>(IReadOnlyList<T>? list, string model, string label, Func<IReadOnlyList<T>, Task> save)
        {
            if (list is null || list.Count == 0) return;
            await save(list); records += list.Count;
            var known = (await store.SyncLogAsync(ct)).FirstOrDefault(x => x.Model == model)?.Count ?? 0;
            await store.RecordSyncAsync(model, label, known + list.Count, now, ct);
        }
        await Log(b.Departments, "hr.department", "Departments", l => store.UpsertDepartmentsAsync(l, ct));
        await Log(b.Jobs, "hr.job", "Jobs", l => store.UpsertJobsAsync(l, ct));
        await Log(b.Employees, "hr.employee", "Employees", l => store.UpsertEmployeesAsync(l, ct));
        if (b.EnvMoves is { Count: > 0 }) { await store.AddEnvMovesAsync(b.EnvMoves, ct); records += b.EnvMoves.Count; }
        await Log(b.Kpis, "hr.kpi", "KPIs", l => store.UpsertKpisAsync(l, ct));
        if (b.Scores is { Count: > 0 })
        {
            var kpis = (await store.KpisAsync(ct)).ToDictionary(k => k.Id);
            var scored = b.Scores.Where(s => kpis.ContainsKey(s.KpiId)).Select(s => s with { Score = HrEngine.ScoreOf(kpis[s.KpiId], s.Actual, s.Score) }).ToList();
            await Log(scored, "hr.kpi.score", "KPI scores", l => store.UpsertScoresAsync(l, ct));
        }
        await Log(b.SkillTargets, "hr.skill.target", "Skill targets", l => store.UpsertSkillTargetsAsync(l, ct));
        await Log(b.EmployeeSkills, "hr.employee.skill", "Skills", l => store.UpsertEmployeeSkillsAsync(l, ct));
        await Log(b.Events, "hr.event", "Events", l => store.UpsertEventsAsync(l, ct));
        var unmapped = new SortedSet<string>(StringComparer.Ordinal);
        if (b.StageChanges is { Count: > 0 })
        {
            var map = (await config.CurrentAsync(ct)).StageMap;
            var events = new List<HrEvent>();
            foreach (var c in b.StageChanges)
            {
                if (map.TryGetValue(c.Stage, out var id) && HrEventCatalog.Valid(c.Area, id)) events.Add(new HrEvent(c.RecordId, c.Area, c.EnvId, c.Type, id, c.At, "mail.tracking.value"));
                else unmapped.Add(c.Stage);
            }
            await Log(events, "mail.tracking.value", "Stage changes", l => store.UpsertEventsAsync(l, ct));
        }
        await Log(b.Cycles, "hr.appraisal.cycle", "Appraisal cycles", l => store.UpsertCyclesAsync(l, ct));
        await Log(b.Appraisals, "hr.appraisal", "Appraisals", l => store.UpsertAppraisalsAsync(l, ct));
        await Log(b.Cases, "mail.activity", "Onboarding and exit cases", l => store.UpsertCasesAsync(l, ct));
        if (b.Steps is { Count: > 0 }) { await store.UpsertStepsAsync(b.Steps, ct); records += b.Steps.Count; }

        var problems = new List<string>();
        var allKpis = await store.KpisAsync(ct);
        foreach (var job in allKpis.Select(k => k.JobId).Distinct().OrderBy(x => x))
            if (HrKpiScoring.WeightProblem(job, allKpis) is { } p) problems.Add(p);
        var rules = await engine.ReevaluateAsync(null, ct);
        var personas = await engine.RecomputePersonasAsync(ct);
        return ServiceResult<HrSyncResult>.Ok(new HrSyncResult(records, rules, personas, problems, unmapped.ToList()));
    }
}

public sealed record HrUploadRejected(int Row, string Reason);
public sealed record HrUploadResult(string Id, string Period, int Rows, int Accepted, IReadOnlyList<HrUploadRejected> Rejected);

/// <summary>The Excel upload for KPIs Odoo does not hold (spec 10): columns employee_ref, kpi_id, period, actual. Each row is validated; the file is kept for audit.</summary>
public sealed class HrKpiUploadService(IHrStore store, HrEngine engine, AuditService audit, IClock clock)
{
    public const int MaxBytes = 5 * 1024 * 1024;
    private static readonly string[] Header = ["employee_ref", "kpi_id", "period", "actual"];

    public async Task<ServiceResult<IReadOnlyList<HrKpiUpload>>> ListAsync(Actor? actor, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrKpiUpload>>(g);
        return ServiceResult<IReadOnlyList<HrKpiUpload>>.Ok((await store.UploadsAsync(ct)).OrderByDescending(u => u.UploadedOn).ToList());
    }

    public async Task<ServiceResult<HrUploadResult>> UploadAsync(Actor? actor, string fileName, byte[] bytes, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<HrUploadResult>(g);
        if (bytes.Length == 0) return ServiceResult<HrUploadResult>.Fail(Failure.Invalid, "The file is empty.");
        if (bytes.Length > MaxBytes) return ServiceResult<HrUploadResult>.Fail(Failure.Invalid, "The file is over 5 MB.");
        IReadOnlyList<string[]> sheet;
        try { sheet = KpiSheetReader.Read(fileName, bytes); }
        catch (Exception e) when (e is FormatException or InvalidDataException or System.Xml.XmlException) { return ServiceResult<HrUploadResult>.Fail(Failure.Invalid, e.Message); }
        if (sheet.Count == 0) return ServiceResult<HrUploadResult>.Fail(Failure.Invalid, "The file has no rows.");
        var head = sheet[0].Select(h => h.Trim().ToLowerInvariant()).ToArray();
        if (!Header.All(h => head.Contains(h))) return ServiceResult<HrUploadResult>.Fail(Failure.Invalid, "The first row must have the columns employee_ref, kpi_id, period and actual.");
        int Col(string n) => Array.IndexOf(head, n);
        string Cell(string[] r, string n) => Col(n) < r.Length ? r[Col(n)] : "";

        var emps = (await store.EmployeesAsync(ct)).ToDictionary(e => e.Ref);
        var kpis = (await store.KpisAsync(ct)).ToDictionary(k => k.Id);
        var moves = await store.EnvMovesAsync(ct);
        var cycles = (await store.CyclesAsync(ct)).Select(c => c.Id).ToHashSet();
        var accepted = new List<HrKpiScore>();
        var rejected = new List<HrUploadRejected>();
        for (var i = 1; i < sheet.Count; i++)
        {
            var row = sheet[i]; var no = i + 1;
            string? Reason()
            {
                var er = Cell(row, "employee_ref"); var period = Cell(row, "period");
                if (!emps.TryGetValue(er, out var emp)) return $"No employee '{er}'.";
                if (!int.TryParse(Cell(row, "kpi_id"), out var kid) || !kpis.TryGetValue(kid, out var kpi)) return $"No KPI '{Cell(row, "kpi_id")}'.";
                if (kpi.JobId != emp.JobId) return "This KPI does not belong to the employee's job.";
                if (kpi.Source == HrKpiSource.Odoo) return "This KPI comes from Odoo, not from Excel.";
                if (!KpiSheetReader.TryNumber(Cell(row, "actual"), out var actual) || actual < 0) return "The actual is not a number.";
                DateOnly first, last;
                if (DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out first)) last = first.AddMonths(1).AddDays(-1);
                else if (cycles.Contains(period)) { first = DateOnly.MinValue; last = DateOnly.MaxValue; }
                else return $"The period '{period}' is not YYYY-MM or a known cycle.";
                if (emp.JoinedOn > last || (emp.DepartedOn is { } d && d < first)) return "The employee was not active in that period.";
                var day = last == DateOnly.MaxValue ? DateOnly.FromDateTime(UaeTime.ToWall(clock.UtcNow)) : last;
                accepted.Add(new HrKpiScore(er, kid, HrEngine.EnvAt(emp, moves, day), period, actual, HrEngine.ScoreOf(kpi, actual, null), HrKpiSource.Excel));
                return null;
            }
            if (Reason() is { } why) rejected.Add(new HrUploadRejected(no, why));
        }
        var periods = accepted.Select(a => a.Period).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        var id = "upl-" + Guid.NewGuid().ToString("N")[..8];
        if (accepted.Count > 0) await store.UpsertScoresAsync(accepted, ct);
        await store.AddUploadAsync(new HrKpiUpload(id, fileName, periods.Count == 0 ? "" : string.Join(", ", periods), accepted.Select(a => a.KpiId).Distinct().OrderBy(x => x).ToList(),
            accepted.Count, rejected.Count, actor!.UserId, clock.UtcNow), bytes, ct);
        if (accepted.Count > 0) await engine.RecomputePersonasAsync(ct);
        await audit.RecordAsync(actor, AuditKind.HrKpiUploaded, new Bi($"Uploaded KPI file {fileName}: {accepted.Count} rows accepted, {rejected.Count} rejected", $"رفع ملف مؤشرات {fileName}: {accepted.Count} مقبولة، {rejected.Count} مرفوضة"), HrAccess.Page, ct);
        return ServiceResult<HrUploadResult>.Ok(new HrUploadResult(id, string.Join(", ", periods), sheet.Count - 1, accepted.Count, rejected));
    }
}
