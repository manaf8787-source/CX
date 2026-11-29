using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

/// <summary>Storage of everything synced from Odoo and of the HR results. Upserts are by the natural key of each record.</summary>
public interface IHrStore
{
    Task UpsertDepartmentsAsync(IEnumerable<HrDepartment> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrDepartment>> DepartmentsAsync(CancellationToken ct = default);
    Task UpsertJobsAsync(IEnumerable<HrJob> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrJob>> JobsAsync(CancellationToken ct = default);
    Task UpsertEmployeesAsync(IEnumerable<HrEmployee> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrEmployee>> EmployeesAsync(CancellationToken ct = default);
    Task AddEnvMovesAsync(IEnumerable<HrEnvMove> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrEnvMove>> EnvMovesAsync(CancellationToken ct = default);
    Task UpsertKpisAsync(IEnumerable<HrKpi> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrKpi>> KpisAsync(CancellationToken ct = default);
    /// <summary>One score per employee, KPI and period; a later one replaces it.</summary>
    Task UpsertScoresAsync(IEnumerable<HrKpiScore> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrKpiScore>> ScoresAsync(CancellationToken ct = default);
    Task UpsertSkillTargetsAsync(IEnumerable<HrSkillTarget> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrSkillTarget>> SkillTargetsAsync(CancellationToken ct = default);
    Task UpsertEmployeeSkillsAsync(IEnumerable<HrEmployeeSkill> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrEmployeeSkill>> EmployeeSkillsAsync(CancellationToken ct = default);
    /// <summary>One event per record, area and event id; a later one replaces it.</summary>
    Task UpsertEventsAsync(IEnumerable<HrEvent> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrEvent>> EventsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<HrSlaRule>> RulesAsync(CancellationToken ct = default);
    Task<HrSlaRule?> GetRuleAsync(string id, CancellationToken ct = default);
    Task SaveRuleAsync(HrSlaRule rule, CancellationToken ct = default);
    Task ReplaceResultsAsync(string ruleId, IEnumerable<HrSlaResult> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrSlaResult>> ResultsAsync(CancellationToken ct = default);
    Task UpsertCyclesAsync(IEnumerable<HrAppraisalCycle> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrAppraisalCycle>> CyclesAsync(CancellationToken ct = default);
    Task UpsertAppraisalsAsync(IEnumerable<HrAppraisal> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrAppraisal>> AppraisalsAsync(CancellationToken ct = default);
    Task UpsertCasesAsync(IEnumerable<HrLifecycleCase> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrLifecycleCase>> CasesAsync(CancellationToken ct = default);
    Task UpsertStepsAsync(IEnumerable<HrLifecycleStep> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrLifecycleStep>> StepsAsync(CancellationToken ct = default);
    /// <summary>The computed personas replace the previous ones.</summary>
    Task ReplacePersonasAsync(IEnumerable<HrPersonaRow> items, CancellationToken ct = default);
    Task<IReadOnlyList<HrPersonaRow>> PersonasAsync(CancellationToken ct = default);
    Task RecordSyncAsync(string model, string label, int count, DateTimeOffset at, CancellationToken ct = default);
    Task<IReadOnlyList<HrSyncEntry>> SyncLogAsync(CancellationToken ct = default);
    Task AddUploadAsync(HrKpiUpload upload, byte[]? file, CancellationToken ct = default);
    Task<IReadOnlyList<HrKpiUpload>> UploadsAsync(CancellationToken ct = default);
}

/// <summary>Settings of the HR page: the persona thresholds and the map from Odoo stage names to event ids.</summary>
public sealed record HrConfig(PersonaThresholds Thresholds, IReadOnlyDictionary<string, string> StageMap);

public interface IHrConfigSource { Task<HrConfig> CurrentAsync(CancellationToken ct = default); }

public sealed class SettingsHrConfigSource(ISettingsStore settings) : IHrConfigSource
{
    public async Task<HrConfig> CurrentAsync(CancellationToken ct = default)
    {
        var t = new PersonaThresholds();
        if ((await settings.CurrentAsync(SettingKeys.HrPersonaThresholds, ct))?.Value is { ValueKind: JsonValueKind.Object } v)
            try { t = v.Deserialize<PersonaThresholds>(PsiJson.Create()) ?? t; } catch (JsonException) { }
        IReadOnlyDictionary<string, string> map = new Dictionary<string, string>();
        if ((await settings.CurrentAsync(SettingKeys.HrStageMap, ct))?.Value is { ValueKind: JsonValueKind.Object } m)
            try { map = m.Deserialize<Dictionary<string, string>>(PsiJson.Create()) ?? []; } catch (JsonException) { }
        return new HrConfig(t, map);
    }
}

public sealed class HrPersonaThresholdsValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.HrPersonaThresholds;

    public string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Object) return "The thresholds are an object: star, needs, relationship, trend, skills.";
        PersonaThresholds? t;
        try { t = value.Deserialize<PersonaThresholds>(PsiJson.Create()); } catch (JsonException) { return "The thresholds are numbers."; }
        if (t is null) return "The thresholds are numbers.";
        if (t.Needs >= t.Star) return "The needs-support limit must be below the star limit.";
        if (t.Star > 100 || t.Needs <= 0 || t.Relationship <= 0 || t.Relationship > 100 || t.Trend <= 0 || t.Skills <= 0) return "A limit is out of range.";
        return null;
    }
}

/// <summary>The stage map: Odoo stage name to an event id of the catalog, so renaming a stage in Odoo does not break a rule.</summary>
public sealed class HrStageMapValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.HrStageMap;

    public string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Object) return "The stage map is an object: stage name to event id.";
        foreach (var p in value.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(p.Name)) return "A stage name cannot be empty.";
            if (p.Value.ValueKind != JsonValueKind.String || !HrEventCatalog.All.Any(e => e.Id == p.Value.GetString())) return $"'{p.Name}' needs an event id of the catalog.";
        }
        return null;
    }
}

public static class HrAccess
{
    public const string Page = "/settings/hr-team";

    /// <summary>The HR director, the Super admin and the Admin only; the CX manager, the CX team, the HR specialist, environment managers, executives and custom roles are refused.</summary>
    public static bool Allowed(RoleId r) => r is RoleId.Hrmgr or RoleId.Admin or RoleId.Useradmin;

    public static ServiceResult<EnvScope> Gate(Actor? actor, EnvId? env)
    {
        if (actor is null) return ServiceResult<EnvScope>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!Allowed(actor.Role)) return ServiceResult<EnvScope>.Fail(Failure.Forbidden, "HR performance is open to the HR director and the admins only.");
        return EnvAccess.Effective(actor, env);
    }

    public static ServiceResult<T> Deny<T>(ServiceResult<EnvScope> g) => ServiceResult<T>.Fail(g.Error!.Value, g.Message!);
}

public sealed record HrEmployeeLine(
    string Ref, EnvId EnvId, int DepartmentId, Bi Department, int JobId, Bi Job, string? ManagerRef, bool CustomerFacing, DateOnly JoinedOn, bool Active, DateOnly? DepartedOn);
public sealed record HrEmployeePage(IReadOnlyList<HrEmployeeLine> Items, int Total, int Page, int Size);

public sealed record HrKpiLine(HrKpi Kpi, bool Gap, int Scored, decimal? AverageActual, decimal? AverageScore, int BelowTarget);

public sealed record HrScoreCell(string Period, decimal? Actual, decimal? Score, bool Below);
public sealed record HrScorecardRow(HrKpi Kpi, bool NotRecorded, IReadOnlyList<HrScoreCell> Periods);
public sealed record HrSkillLine(int SkillId, string Skill, int Level, int Target);
public sealed record HrAppraisalLine(string CycleId, AppraisalStatus Status, int? Rating, bool Late);
public sealed record HrProfile(
    HrEmployeeLine Header, Bi? Division, string PersonaId, string ActionId, decimal? Results, decimal? Skills, decimal? Trend,
    IReadOnlyList<HrScorecardRow> Scorecard, IReadOnlyList<HrSkillLine> SkillLines, IReadOnlyList<HrAppraisalLine> Appraisals, IReadOnlyList<HrEnvMove> EnvironmentHistory);

public sealed record HrPersonaGroup(string PersonaId, int Count, IReadOnlyList<string> Employees);
public sealed record HrPersonaOverview(IReadOnlyList<HrPersonaGroup> Personas, int Total, DateTimeOffset? ComputedAt);

public sealed record HrAppraisalOverview(
    HrAppraisalCycle Cycle, int DaysLeft, int NotStarted, int Late, int SelfReview, int ManagerReview, int Done, IReadOnlyList<int> RatingDistribution,
    IReadOnlyList<HrDepartmentProgress> ByDepartment, IReadOnlyList<HrAppraisalOpen> Open);
public sealed record HrDepartmentProgress(int DepartmentId, Bi Department, int Total, int Done);
public sealed record HrAppraisalOpen(string EmployeeRef, AppraisalStatus Status, bool Late, EnvId EnvId);

public sealed record HrLifecycleStepLine(string StepId, LifecycleOwner Owner, bool CustomerImpact, DateOnly? DoneOn);
public sealed record HrLifecycleLine(HrLifecycleCase Case, IReadOnlyList<HrLifecycleStepLine> Steps, bool Late);
public sealed record HrLifecycleOverview(IReadOnlyList<HrLifecycleLine> Cases, int Late);

public sealed record HrSyncLine(string Model, string Label, int Count, DateTimeOffset? LastSync, string State);

/// <summary>The read side of the HR performance page (spec 4, 6 to 10). Every call checks the role and the environment scope.</summary>
public sealed class HrDirectoryService(IHrStore store, IHrConfigSource config, IClock clock)
{
    public const int MaxPage = 200;

    private static Bi B(string en, string ar) => new(en, ar);

    private async Task<(Dictionary<int, HrDepartment> D, Dictionary<int, HrJob> J)> LookupsAsync(CancellationToken ct) =>
        ((await store.DepartmentsAsync(ct)).ToDictionary(d => d.Id), (await store.JobsAsync(ct)).ToDictionary(j => j.Id));

    private static HrEmployeeLine Line(HrEmployee e, Dictionary<int, HrDepartment> d, Dictionary<int, HrJob> j) => new(
        e.Ref, e.EnvId, e.DepartmentId, d.TryGetValue(e.DepartmentId, out var dep) ? B(dep.NameEn, dep.NameAr) : B("", ""),
        e.JobId, j.TryGetValue(e.JobId, out var job) ? B(job.NameEn, job.NameAr) : B("", ""), e.ManagerRef, e.CustomerFacing, e.JoinedOn, e.Active, e.DepartedOn);

    public async Task<ServiceResult<HrEmployeePage>> EmployeesAsync(Actor? actor, EnvId? env, int? departmentId, bool? customerFacing, string? status, int page, int size, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrEmployeePage>(g);
        if (status is not (null or "active" or "departed")) return ServiceResult<HrEmployeePage>.Fail(Failure.Invalid, "Status is active or departed.");
        var (d, j) = await LookupsAsync(ct);
        var all = (await store.EmployeesAsync(ct)).Where(e => g.Value.Includes(e.EnvId) && (departmentId is null || e.DepartmentId == departmentId)
            && (customerFacing is null || e.CustomerFacing == customerFacing) && (status is null || e.Active == (status == "active"))).OrderBy(e => e.Ref, StringComparer.Ordinal).ToList();
        size = Math.Clamp(size, 1, MaxPage); page = Math.Max(1, page);
        return ServiceResult<HrEmployeePage>.Ok(new HrEmployeePage(all.Skip((page - 1) * size).Take(size).Select(e => Line(e, d, j)).ToList(), all.Count, page, size));
    }

    /// <summary>KPI definitions with the averaged actual and score and the number of scores below 80%. A KPI with source not recorded is a gap, never zero.</summary>
    public async Task<ServiceResult<IReadOnlyList<HrKpiLine>>> KpisAsync(Actor? actor, int? jobId, HrKpiType? type, EnvId? env, string? period, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrKpiLine>>(g);
        var jobs = (await store.JobsAsync(ct)).Where(x => g.Value.Includes(x.EnvId)).Select(x => x.Id).ToHashSet();
        var scores = (await store.ScoresAsync(ct)).Where(s => g.Value.Includes(s.EnvId) && (period is null || s.Period == period)).ToList();
        var lines = new List<HrKpiLine>();
        foreach (var k in (await store.KpisAsync(ct)).Where(k => jobs.Contains(k.JobId) && (jobId is null || k.JobId == jobId) && (type is null || k.Type == type)).OrderBy(k => k.JobId).ThenBy(k => k.Id))
        {
            var mine = scores.Where(s => s.KpiId == k.Id).ToList();
            var gap = k.Source == HrKpiSource.NotRecorded && mine.Count == 0;
            lines.Add(new HrKpiLine(k, gap, mine.Count, mine.Count == 0 ? null : Math.Round(mine.Average(s => s.Actual), 2),
                mine.Count == 0 ? null : Math.Round(mine.Average(s => s.Score), 1), mine.Count(s => s.Score < HrKpiScoring.BelowPct)));
        }
        return ServiceResult<IReadOnlyList<HrKpiLine>>.Ok(lines);
    }

    public async Task<ServiceResult<HrProfile>> ProfileAsync(Actor? actor, string employeeRef, EnvId? env, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrProfile>(g);
        var emp = (await store.EmployeesAsync(ct)).FirstOrDefault(e => e.Ref == employeeRef && g.Value.Includes(e.EnvId));
        if (emp is null) return ServiceResult<HrProfile>.Fail(Failure.NotFound, "No such employee in this environment.");
        var (d, j) = await LookupsAsync(ct);
        var kpis = (await store.KpisAsync(ct)).Where(k => k.JobId == emp.JobId).OrderBy(k => k.Id).ToList();
        var scores = (await store.ScoresAsync(ct)).Where(s => s.EmployeeRef == employeeRef).ToList();
        var periods = scores.Select(s => s.Period).Distinct().OrderBy(p => p, StringComparer.Ordinal).TakeLast(HrPersonas.Periods).ToList();
        var card = kpis.Select(k => new HrScorecardRow(k, k.Source == HrKpiSource.NotRecorded && !scores.Any(s => s.KpiId == k.Id),
            periods.Select(p => { var s = scores.FirstOrDefault(x => x.KpiId == k.Id && x.Period == p); return new HrScoreCell(p, s?.Actual, s?.Score, s is not null && s.Score < HrKpiScoring.BelowPct); }).ToList())).ToList();
        var targets = (await store.SkillTargetsAsync(ct)).Where(t => t.JobId == emp.JobId).ToList();
        var have = (await store.EmployeeSkillsAsync(ct)).Where(s => s.EmployeeRef == employeeRef).ToDictionary(s => s.SkillId, s => s.Level);
        var skills = targets.Select(t => new HrSkillLine(t.SkillId, t.SkillName, have.GetValueOrDefault(t.SkillId), t.Level)).ToList();
        var cfg = await config.CurrentAsync(ct);
        var stored = (await store.PersonasAsync(ct)).FirstOrDefault(p => p.EmployeeRef == employeeRef);
        var kt = kpis.ToDictionary(k => k.Id, k => k.Type);
        var (results, trend) = HrPersonas.Signals(scores.Where(s => kt.ContainsKey(s.KpiId)).Select(s => (s.Period, kt[s.KpiId], s.Score)));
        var sk = HrPersonas.SkillsSignal(skills.Select(s => (s.Level, s.Target)));
        var persona = HrPersonas.Classify(results, sk, trend, cfg.Thresholds);
        var cycles = (await store.CyclesAsync(ct)).ToDictionary(c => c.Id);
        var today = DateOnly.FromDateTime(UaeTime.ToWall(clock.UtcNow));
        var apps = (await store.AppraisalsAsync(ct)).Where(a => a.EmployeeRef == employeeRef).Select(a => new HrAppraisalLine(a.CycleId, a.Status, a.Rating,
            a.Status == AppraisalStatus.NotStarted && cycles.TryGetValue(a.CycleId, out var c) && c.Deadline < today)).ToList();
        var moves = (await store.EnvMovesAsync(ct)).Where(m => m.EmployeeRef == employeeRef).OrderBy(m => m.On).ToList();
        Bi? division = null;
        if (d.TryGetValue(emp.DepartmentId, out var dep))
        {
            var top = dep;
            for (var guard = 0; top.ParentId is { } pid && d.TryGetValue(pid, out var parent) && guard < 10; guard++) top = parent;
            division = B(top.NameEn, top.NameAr);
        }
        _ = stored; // the stored row is for history; the profile always shows the live signals
        return ServiceResult<HrProfile>.Ok(new HrProfile(Line(emp, d, j), division, persona.PersonaId, persona.ActionId, results, sk, trend, card, skills, apps, moves));
    }

    public async Task<ServiceResult<HrPersonaOverview>> PersonasAsync(Actor? actor, EnvId? env, bool? customerFacing, int? departmentId, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrPersonaOverview>(g);
        var emps = (await store.EmployeesAsync(ct)).Where(e => e.Active && g.Value.Includes(e.EnvId) && (customerFacing is null || e.CustomerFacing == customerFacing)
            && (departmentId is null || e.DepartmentId == departmentId)).Select(e => e.Ref).ToHashSet();
        var rows = (await store.PersonasAsync(ct)).Where(p => emps.Contains(p.EmployeeRef)).ToList();
        var groups = HrPersonas.Ids.Select(id => { var m = rows.Where(r => r.PersonaId == id).Select(r => r.EmployeeRef).OrderBy(x => x, StringComparer.Ordinal).ToList(); return new HrPersonaGroup(id, m.Count, m); }).ToList();
        return ServiceResult<HrPersonaOverview>.Ok(new HrPersonaOverview(groups, rows.Count, rows.Count == 0 ? null : rows.Max(r => r.ComputedAt)));
    }

    public async Task<ServiceResult<IReadOnlyList<HrAppraisalCycle>>> CyclesAsync(Actor? actor, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrAppraisalCycle>>(g);
        return ServiceResult<IReadOnlyList<HrAppraisalCycle>>.Ok((await store.CyclesAsync(ct)).OrderByDescending(c => c.Deadline).ToList());
    }

    /// <summary>Counts per status for one cycle (the latest when none is named); not started becomes late once the deadline has passed.</summary>
    public async Task<ServiceResult<HrAppraisalOverview>> AppraisalsAsync(Actor? actor, string? cycleId, EnvId? env, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrAppraisalOverview>(g);
        var cycles = await store.CyclesAsync(ct);
        var cycle = cycleId is null ? cycles.OrderByDescending(c => c.Deadline).FirstOrDefault() : cycles.FirstOrDefault(c => c.Id == cycleId);
        if (cycle is null) return ServiceResult<HrAppraisalOverview>.Fail(Failure.NotFound, "No such appraisal cycle.");
        var today = DateOnly.FromDateTime(UaeTime.ToWall(clock.UtcNow));
        var pastDeadline = cycle.Deadline < today;
        var list = (await store.AppraisalsAsync(ct)).Where(a => a.CycleId == cycle.Id && g.Value.Includes(a.EnvId)).ToList();
        var emps = (await store.EmployeesAsync(ct)).ToDictionary(e => e.Ref);
        var (d, _) = await LookupsAsync(ct);
        int Count(AppraisalStatus s) => list.Count(a => a.Status == s);
        var late = pastDeadline ? Count(AppraisalStatus.NotStarted) : 0;
        var dist = Enumerable.Range(1, 5).Select(r => list.Count(a => a.Status == AppraisalStatus.Done && a.Rating == r)).ToList();
        var byDept = list.Where(a => emps.ContainsKey(a.EmployeeRef)).GroupBy(a => emps[a.EmployeeRef].DepartmentId).Select(x =>
            new HrDepartmentProgress(x.Key, d.TryGetValue(x.Key, out var dep) ? B(dep.NameEn, dep.NameAr) : B("", ""), x.Count(), x.Count(a => a.Status == AppraisalStatus.Done))).OrderBy(x => x.DepartmentId).ToList();
        var open = list.Where(a => a.Status != AppraisalStatus.Done).OrderBy(a => a.EmployeeRef, StringComparer.Ordinal)
            .Select(a => new HrAppraisalOpen(a.EmployeeRef, a.Status, a.Status == AppraisalStatus.NotStarted && pastDeadline, a.EnvId)).ToList();
        return ServiceResult<HrAppraisalOverview>.Ok(new HrAppraisalOverview(cycle, cycle.Deadline.DayNumber - today.DayNumber,
            Count(AppraisalStatus.NotStarted) - late, late, Count(AppraisalStatus.SelfReview), Count(AppraisalStatus.ManagerReview), Count(AppraisalStatus.Done), dist, byDept, open));
    }

    public async Task<ServiceResult<HrLifecycleOverview>> LifecycleAsync(Actor? actor, LifecycleKind? kind, EnvId? env, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrLifecycleOverview>(g);
        var today = DateOnly.FromDateTime(UaeTime.ToWall(clock.UtcNow));
        var steps = await store.StepsAsync(ct);
        var cases = (await store.CasesAsync(ct)).Where(c => g.Value.Includes(c.EnvId) && (kind is null || c.Kind == kind)).OrderBy(c => c.KeyDate).ToList();
        var lines = cases.Select(c => new HrLifecycleLine(c, steps.Where(s => s.CaseId == c.Id).Select(s => new HrLifecycleStepLine(s.StepId, s.Owner, s.CustomerImpact, s.DoneOn)).ToList(), HrLifecycle.Late(c, steps, today))).ToList();
        return ServiceResult<HrLifecycleOverview>.Ok(new HrLifecycleOverview(lines, lines.Count(l => l.Late)));
    }

    public static readonly IReadOnlyList<(string Model, string Label)> Models =
    [
        ("hr.employee", "Employees"), ("hr.department", "Departments"), ("hr.job", "Jobs"), ("hr.appraisal", "Appraisals"), ("hr.applicant", "Recruitment"),
        ("mail.activity", "Onboarding and exit activities"), ("mail.tracking.value", "Stage changes"), ("hr.employee.skill", "Skills"),
    ];

    /// <summary>Per Odoo model: records, last sync and the state (ok, late after an hour without a sync, not connected).</summary>
    public async Task<ServiceResult<IReadOnlyList<HrSyncLine>>> SyncStatusAsync(Actor? actor, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrSyncLine>>(g);
        var log = (await store.SyncLogAsync(ct)).ToDictionary(x => x.Model);
        var now = clock.UtcNow;
        var lines = Models.Select(m => log.TryGetValue(m.Model, out var e)
            ? new HrSyncLine(m.Model, m.Label, e.Count, e.LastSync, e.LastSync is null ? "not_connected" : now - e.LastSync > TimeSpan.FromHours(1) ? "late" : "ok")
            : new HrSyncLine(m.Model, m.Label, 0, null, "not_connected")).ToList();
        return ServiceResult<IReadOnlyList<HrSyncLine>>.Ok(lines);
    }
}
