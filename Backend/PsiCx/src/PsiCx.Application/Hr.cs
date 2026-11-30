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
}

/// <summary>Settings of the HR page: the persona thresholds and the map from Odoo stage names to event ids.</summary>
public sealed record HrConfig(PersonaThresholds Thresholds, IReadOnlyDictionary<string, string> StageMap);

public interface IHrConfigSource { Task<HrConfig> CurrentAsync(CancellationToken ct = default); }

public sealed class SettingsHrConfigSource(ISettingsStore settings) : IHrConfigSource
{
    /// <summary>
    /// 30 Nov: the Odoo stage map until HR saves one: the same rows the HR page shows by default (DEFAULT_STAGE_MAP in
    /// React-Frontend/src/data/hrSla.ts). Before, the server read an empty map, so every Odoo stage change came back "unmapped" while
    /// the page showed a map.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultStageMap = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["New"] = "applied",
        ["Initial Qualification"] = "screening",
        ["First Interview"] = "interview",
        ["Second Interview"] = HrStageMapValidator.Ignore,
        ["Contract Proposal"] = "offer",
        ["Contract Signed"] = "hired",
        ["Refused"] = "cancelled",
        ["To Submit"] = HrStageMapValidator.Ignore,
        ["Submitted"] = "submitted",
        ["Approved"] = "approved",
        ["Done"] = "closed",
        ["Cancelled"] = "cancelled",
    };

    public async Task<HrConfig> CurrentAsync(CancellationToken ct = default)
    {
        var t = new PersonaThresholds();
        if ((await settings.CurrentAsync(SettingKeys.HrPersonaThresholds, ct))?.Value is { ValueKind: JsonValueKind.Object } v)
            try { t = v.Deserialize<PersonaThresholds>(PsiJson.Create()) ?? t; } catch (JsonException) { }
        var map = DefaultStageMap;
        if ((await settings.CurrentAsync(SettingKeys.HrStageMap, ct))?.Value is { ValueKind: JsonValueKind.Object } m)
            try { map = m.Deserialize<Dictionary<string, string>>(PsiJson.Create()) ?? []; } catch (JsonException) { }
        return new HrConfig(t, map);
    }
}

public sealed class HrPersonaThresholdsValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.HrPersonaThresholds;

    /// <summary>Spec 12.4: low &lt; gap ≤ high ≤ 100; 1 ≤ trend ≤ 50; 50 ≤ skills ≤ 150.</summary>
    public string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Object) return "The criteria are an object: high, gap, low, trend, skills.";
        PersonaThresholds? t;
        try { t = value.Deserialize<PersonaThresholds>(PsiJson.Create()); } catch (JsonException) { return "The criteria are numbers."; }
        if (t is null) return "The criteria are numbers.";
        if (!(t.Low < t.Gap && t.Gap <= t.High && t.High <= 100)) return "The limits must satisfy low < gap ≤ high ≤ 100.";
        if (t.Low <= 0) return "The low limit must be above 0.";
        if (t.Trend < 1 || t.Trend > 50) return "The trend is between 1 and 50 points.";
        if (t.Skills < 50 || t.Skills > 150) return "The skills limit is between 50 and 150.";
        return null;
    }
}

/// <summary>Saving the persona criteria recomputes every persona (spec 12.4).</summary>
public sealed class HrSettingsHook(HrEngine engine) : ISettingChangeHook
{
    public bool Handles(string key) => key == SettingKeys.HrPersonaThresholds;
    public async Task OnChangedAsync(string key, CancellationToken ct = default) => await engine.RecomputePersonasAsync(ct);
}

/// <summary>
/// The stage map (spec 12.5): an Odoo stage name, or "model|stage name" to tell the same name apart on hr.applicant and approval.request, to an event id of the catalog,
/// to "cancelled" (record not measured) or to "ignore". Renaming a stage in Odoo does not break a rule.
/// </summary>
public sealed class HrStageMapValidator : ISettingValidator
{
    public const string Ignore = "ignore";
    public bool Handles(string key) => key == SettingKeys.HrStageMap;

    public string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Object) return "The stage map is an object: stage name to event id.";
        foreach (var p in value.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(p.Name)) return "A stage name cannot be empty.";
            var id = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
            if (id is null || (id != Ignore && !HrEventCatalog.All.Any(e => e.Id == id))) return $"'{p.Name}' needs an event id of the catalog, 'cancelled' or 'ignore'.";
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

/// <summary>One row of the employees list. Name, email and mobile are for the three roles that open the page (spec 12.1); the persona and its three signals let the list be filtered by persona.</summary>
public sealed record HrEmployeeLine(
    string Ref, EnvId EnvId, int DepartmentId, Bi Department, int DivisionId, Bi Division, int JobId, Bi Job, string? ManagerRef, bool CustomerFacing, DateOnly JoinedOn, bool Active, DateOnly? DepartedOn,
    Bi? Name, string? WorkEmail, string? MobilePhone, string? Grade, HrContract? Contract, string? PersonaId, decimal? Results, decimal? Skills, decimal? Trend);
public sealed record HrEmployeePage(IReadOnlyList<HrEmployeeLine> Items, int Total, int Page, int Size);

/// <summary>The employees filters: q matches the reference, name, email, department, division or job; a phone number matches on 3 or more digits.</summary>
public sealed record HrEmployeeQuery(EnvId? Env = null, string? Q = null, int? Division = null, int? Department = null, bool? CustomerFacing = null, string? Persona = null, string? Status = null);

public sealed record HrKpiLine(HrKpi Kpi, bool Gap, int Scored, decimal? AverageActual, decimal? AverageScore, int BelowTarget);

public sealed record HrScoreCell(string Period, decimal? Actual, decimal? Score, bool Below);
public sealed record HrScorecardRow(HrKpi Kpi, bool NotRecorded, IReadOnlyList<HrScoreCell> Periods);
public sealed record HrSkillLine(int SkillId, string Skill, int Level, int Target);
public sealed record HrAppraisalLine(string CycleId, AppraisalStatus Status, int? Rating, bool Late);
public sealed record HrManagerLink(string Ref, Bi? Name);
public sealed record HrProfile(
    HrEmployeeLine Header, Bi? Division, string PersonaId, string ActionId, decimal? Results, decimal? Skills, decimal? Trend,
    IReadOnlyList<HrScorecardRow> Scorecard, IReadOnlyList<HrSkillLine> SkillLines, IReadOnlyList<HrAppraisalLine> Appraisals, IReadOnlyList<HrEnvMove> EnvironmentHistory,
    string? Office, HrManagerLink? Manager, int TeamSize, decimal YearsOfService, IReadOnlyList<string> Languages, IReadOnlyList<HrDated> Trainings, IReadOnlyList<HrDated> Recognitions);

public sealed record HrKpiSourceLine(HrKpi Kpi, Bi Job, HrKpiSource Source);
public sealed record HrKpiSources(IReadOnlyList<HrKpiSourceLine> Lines, IReadOnlyList<HrKpiSourceLine> Gaps);
public sealed record HrCrmMissing(string Ref, Bi? Name, Bi Job);
public sealed record HrCrmLinks(int Measured, int Linked, IReadOnlyList<HrCrmMissing> Missing);
public sealed record HrExport(string FileName, string Csv, int Rows);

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

public sealed record HrSyncLine(string Model, string Label, string System, int Count, DateTimeOffset? LastSync, string State);

/// <summary>The read side of the HR performance page (spec 4, 6 to 10). Every call checks the role and the environment scope.</summary>
public sealed class HrDirectoryService(IHrStore store, IHrConfigSource config, IClock clock)
{
    public const int MaxPage = 200;

    private static Bi B(string en, string ar) => new(en, ar);

    private async Task<(Dictionary<int, HrDepartment> D, Dictionary<int, HrJob> J)> LookupsAsync(CancellationToken ct) =>
        ((await store.DepartmentsAsync(ct)).ToDictionary(d => d.Id), (await store.JobsAsync(ct)).ToDictionary(j => j.Id));

    private static HrDepartment DivisionOf(HrDepartment dep, Dictionary<int, HrDepartment> d)
    {
        var top = dep;
        for (var guard = 0; top.ParentId is { } pid && d.TryGetValue(pid, out var parent) && guard < 10; guard++) top = parent;
        return top;
    }

    private static HrEmployeeLine Line(HrEmployee e, Dictionary<int, HrDepartment> d, Dictionary<int, HrJob> j, HrPersonaRow? persona)
    {
        d.TryGetValue(e.DepartmentId, out var dep);
        var div = dep is null ? null : DivisionOf(dep, d);
        j.TryGetValue(e.JobId, out var job);
        return new HrEmployeeLine(e.Ref, e.EnvId, e.DepartmentId, dep is null ? B("", "") : B(dep.NameEn, dep.NameAr), div?.Id ?? e.DepartmentId, div is null ? B("", "") : B(div.NameEn, div.NameAr),
            e.JobId, job is null ? B("", "") : B(job.NameEn, job.NameAr), e.ManagerRef, e.CustomerFacing, e.JoinedOn, e.Active, e.DepartedOn,
            e.Name, e.WorkEmail, e.MobilePhone, e.Grade, e.Contract, persona?.PersonaId, persona?.Results, persona?.Skills, persona?.Trend);
    }

    private static string Digits(string s) => new(s.Where(char.IsDigit).ToArray());

    private static bool Matches(HrEmployeeLine l, string q)
    {
        var n = q.Trim().ToLowerInvariant();
        bool Has(string? v) => v is not null && v.ToLowerInvariant().Contains(n);
        if (Has(l.Ref) || Has(l.Name?.En) || Has(l.Name?.Ar) || Has(l.WorkEmail) || Has(l.Department.En) || Has(l.Department.Ar) || Has(l.Division.En) || Has(l.Division.Ar) || Has(l.Job.En) || Has(l.Job.Ar)) return true;
        var plain = n.Replace(" ", "").Replace("+", "");
        return plain.Length >= 3 && plain.All(char.IsDigit) && l.MobilePhone is { } m && Digits(m).Contains(plain);
    }

    /// <summary>Every employee that matches, in reference order (the page and the CSV export share this).</summary>
    public async Task<ServiceResult<IReadOnlyList<HrEmployeeLine>>> ListAsync(Actor? actor, HrEmployeeQuery f, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, f.Env);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrEmployeeLine>>(g);
        if (f.Status is not (null or "active" or "departed")) return ServiceResult<IReadOnlyList<HrEmployeeLine>>.Fail(Failure.Invalid, "Status is active or departed.");
        if (f.Persona is not null && !HrPersonas.Ids.Contains(f.Persona)) return ServiceResult<IReadOnlyList<HrEmployeeLine>>.Fail(Failure.Invalid, $"Unknown persona '{f.Persona}'.");
        var (d, j) = await LookupsAsync(ct);
        var personas = (await store.PersonasAsync(ct)).ToDictionary(p => p.EmployeeRef);
        var lines = (await store.EmployeesAsync(ct)).Where(e => g.Value.Includes(e.EnvId) && (f.Department is null || e.DepartmentId == f.Department)
                && (f.CustomerFacing is null || e.CustomerFacing == f.CustomerFacing) && (f.Status is null || e.Active == (f.Status == "active")))
            .OrderBy(e => e.Ref, StringComparer.Ordinal).Select(e => Line(e, d, j, personas.GetValueOrDefault(e.Ref)))
            .Where(l => (f.Division is null || l.DivisionId == f.Division) && (f.Persona is null || l.PersonaId == f.Persona) && (string.IsNullOrWhiteSpace(f.Q) || Matches(l, f.Q))).ToList();
        return ServiceResult<IReadOnlyList<HrEmployeeLine>>.Ok(lines);
    }

    public async Task<ServiceResult<HrEmployeePage>> EmployeesAsync(Actor? actor, HrEmployeeQuery f, int page, int size, CancellationToken ct = default)
    {
        var all = await ListAsync(actor, f, ct);
        if (!all.IsOk) return ServiceResult<HrEmployeePage>.Fail(all.Error!.Value, all.Message!);
        size = Math.Clamp(size, 1, MaxPage); page = Math.Max(1, page);
        return ServiceResult<HrEmployeePage>.Ok(new HrEmployeePage(all.Value!.Skip((page - 1) * size).Take(size).ToList(), all.Value!.Count, page, size));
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
        var allEmps = await store.EmployeesAsync(ct);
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
        if (d.TryGetValue(emp.DepartmentId, out var dep)) { var top = DivisionOf(dep, d); division = B(top.NameEn, top.NameAr); }
        _ = stored; // the stored row is for history; the profile always shows the live signals
        var boss = emp.ManagerRef is null ? null : allEmps.FirstOrDefault(x => x.Ref == emp.ManagerRef);
        var end = emp.DepartedOn ?? today;
        var years = Math.Round((decimal)Math.Max(0, end.DayNumber - emp.JoinedOn.DayNumber) / 365.25m, 1);
        var line = Line(emp, d, j, new HrPersonaRow(emp.Ref, persona.PersonaId, results, sk, trend, clock.UtcNow));
        return ServiceResult<HrProfile>.Ok(new HrProfile(line, division, persona.PersonaId, persona.ActionId, results, sk, trend, card, skills, apps, moves,
            emp.WorkLocation, emp.ManagerRef is null ? null : new HrManagerLink(emp.ManagerRef, boss?.Name), allEmps.Count(x => x.Active && x.ManagerRef == emp.Ref), years,
            emp.Languages ?? [], emp.Trainings ?? [], emp.Recognitions ?? []));
    }

    /// <summary>Source of each KPI, and the KPIs no system records yet (spec 10).</summary>
    public async Task<ServiceResult<HrKpiSources>> KpiSourcesAsync(Actor? actor, EnvId? env, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrKpiSources>(g);
        var (_, j) = await LookupsAsync(ct);
        var lines = (await store.KpisAsync(ct)).Where(k => j.TryGetValue(k.JobId, out var job) && g.Value.Includes(job.EnvId)).OrderBy(k => k.JobId).ThenBy(k => k.Id)
            .Select(k => new HrKpiSourceLine(k, B(j[k.JobId].NameEn, j[k.JobId].NameAr), k.Source)).ToList();
        return ServiceResult<HrKpiSources>.Ok(new HrKpiSources(lines, lines.Where(l => l.Source == HrKpiSource.NotRecorded).ToList()));
    }

    /// <summary>Active employees in CRM-measured jobs and how many have a crm_user_id; the missing ones get no CRM results, nothing is guessed (spec 13.2).</summary>
    public async Task<ServiceResult<HrCrmLinks>> CrmLinksAsync(Actor? actor, EnvId? env, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, env);
        if (!g.IsOk) return HrAccess.Deny<HrCrmLinks>(g);
        var (_, j) = await LookupsAsync(ct);
        var crmJobs = (await store.KpisAsync(ct)).Where(k => k.Source == HrKpiSource.Crm).Select(k => k.JobId).ToHashSet();
        var measured = (await store.EmployeesAsync(ct)).Where(e => e.Active && crmJobs.Contains(e.JobId) && g.Value.Includes(e.EnvId)).OrderBy(e => e.Ref, StringComparer.Ordinal).ToList();
        var missing = measured.Where(e => string.IsNullOrWhiteSpace(e.CrmUserId)).Select(e => new HrCrmMissing(e.Ref, e.Name, j.TryGetValue(e.JobId, out var job) ? B(job.NameEn, job.NameAr) : B("", ""))).ToList();
        return ServiceResult<HrCrmLinks>.Ok(new HrCrmLinks(measured.Count, measured.Count - missing.Count, missing));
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

    public static readonly IReadOnlyList<(string Model, string Label, string System)> Models =
    [
        ("hr.employee", "Employees", "odoo"), ("hr.department", "Departments", "odoo"), ("hr.job", "Jobs", "odoo"), ("hr.appraisal", "Appraisals", "odoo"), ("hr.applicant", "Recruitment", "odoo"),
        ("mail.activity", "Onboarding and exit activities", "odoo"), ("mail.tracking.value", "Stage changes", "odoo"), ("hr.employee.skill", "Skills", "odoo"),
        ("crm.leads", "CRM leads", "crm"), ("crm.activities", "CRM activities", "crm"), ("crm.deals", "CRM deals", "crm"), ("crm.leases", "CRM leases", "crm"), ("crm.maintenance", "CRM maintenance", "crm"),
    ];

    /// <summary>Per source (the Odoo models and the CRM results): records, last sync and the state (ok, late after an hour without a sync, not connected).</summary>
    public async Task<ServiceResult<IReadOnlyList<HrSyncLine>>> SyncStatusAsync(Actor? actor, CancellationToken ct = default)
    {
        var g = HrAccess.Gate(actor, null);
        if (!g.IsOk) return HrAccess.Deny<IReadOnlyList<HrSyncLine>>(g);
        var log = (await store.SyncLogAsync(ct)).ToDictionary(x => x.Model);
        var now = clock.UtcNow;
        var lines = Models.Select(m => log.TryGetValue(m.Model, out var e)
            ? new HrSyncLine(m.Model, m.Label, m.System, e.Count, e.LastSync, e.LastSync is null ? "not_connected" : now - e.LastSync > TimeSpan.FromHours(1) ? "late" : "ok")
            : new HrSyncLine(m.Model, m.Label, m.System, 0, null, "not_connected")).ToList();
        return ServiceResult<IReadOnlyList<HrSyncLine>>.Ok(lines);
    }
}

/// <summary>
/// The CSV export of the employees list (spec 12.2). Needs the page roles and the per-person export permission; the export is written to the audit log.
/// Cells that start with = + - @ get a leading apostrophe so a spreadsheet never runs them as a formula.
/// </summary>
public sealed class HrExportService(HrDirectoryService dir, IUserStore users, AuditService audit, IClock clock)
{
    private static readonly string[] Header = ["reference", "name", "email", "phone", "environment", "division", "department", "job", "grade", "contract", "manager", "customer_facing", "joined", "status", "persona", "results_pct", "skills_vs_target_pct", "trend"];

    internal static string Cell(string? v)
    {
        v ??= "";
        if (v.Length > 0 && (v[0] is '=' or '+' or '-' or '@' or '\t' or '\r')) v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    private static string N(decimal? v) => v?.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    public async Task<ServiceResult<HrExport>> ExportAsync(Actor? actor, HrEmployeeQuery f, CancellationToken ct = default)
    {
        var list = await dir.ListAsync(actor, f, ct);
        if (!list.IsOk) return ServiceResult<HrExport>.Fail(list.Error!.Value, list.Message!);
        var user = await users.GetAsync(actor!.UserId, ct);
        if (user is null || !user.CanExport) return ServiceResult<HrExport>.Fail(Failure.Forbidden, "Exporting needs the export permission.");
        var sb = new System.Text.StringBuilder(string.Join(",", Header)).Append("\r\n");
        foreach (var l in list.Value!)
            sb.Append(string.Join(",", new[]
            {
                l.Ref, l.Name?.En, l.WorkEmail, l.MobilePhone, l.EnvId.ToString().ToLowerInvariant(), l.Division.En, l.Department.En, l.Job.En, l.Grade, l.Contract is { } c ? System.Text.RegularExpressions.Regex.Replace(c.ToString(), "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant() : null,
                l.ManagerRef, l.CustomerFacing ? "yes" : "no", l.JoinedOn.ToString("yyyy-MM-dd"), l.Active ? "active" : "departed", l.PersonaId, N(l.Results), N(l.Skills), N(l.Trend),
            }.Select(Cell))).Append("\r\n");
        var day = DateOnly.FromDateTime(UaeTime.ToWall(clock.UtcNow));
        await audit.RecordAsync(actor, AuditKind.DataExported, new Bi($"Exported {list.Value!.Count} employees from HR performance", $"صدّر {list.Value!.Count} موظف من أداء الموارد البشرية"), HrAccess.Page, ct);
        return ServiceResult<HrExport>.Ok(new HrExport($"hr-employees-{day:yyyy-MM-dd}.csv", sb.ToString(), list.Value!.Count));
    }
}
