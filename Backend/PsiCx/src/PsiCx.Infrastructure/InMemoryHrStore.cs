using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Infrastructure;

/// <summary>Development storage of the HR data. The real one is a database behind the same interface.</summary>
public sealed class InMemoryHrStore : IHrStore
{
    private readonly object _gate = new();
    private readonly Dictionary<int, HrDepartment> _departments = [];
    private readonly Dictionary<int, HrJob> _jobs = [];
    private readonly Dictionary<string, HrEmployee> _employees = [];
    private readonly List<HrEnvMove> _moves = [];
    private readonly Dictionary<int, HrKpi> _kpis = [];
    private readonly Dictionary<(string, int, string), HrKpiScore> _scores = [];
    private readonly Dictionary<(int, int), HrSkillTarget> _targets = [];
    private readonly Dictionary<(string, int), HrEmployeeSkill> _skills = [];
    private readonly Dictionary<(string, SlaArea, string), HrEvent> _events = [];
    private readonly Dictionary<string, HrSlaRule> _rules = [];
    private readonly Dictionary<string, List<HrSlaResult>> _results = [];
    private readonly Dictionary<string, HrAppraisalCycle> _cycles = [];
    private readonly Dictionary<(string, string), HrAppraisal> _appraisals = [];
    private readonly Dictionary<string, HrLifecycleCase> _cases = [];
    private readonly Dictionary<(string, string), HrLifecycleStep> _steps = [];
    private List<HrPersonaRow> _personas = [];
    private readonly Dictionary<string, HrSyncEntry> _sync = [];
    private readonly List<HrKpiUpload> _uploads = [];
    public readonly Dictionary<string, byte[]> Files = [];

    private Task Put<TKey, T>(Dictionary<TKey, T> d, IEnumerable<T> items, Func<T, TKey> key) where TKey : notnull
    {
        lock (_gate) foreach (var i in items) d[key(i)] = i;
        return Task.CompletedTask;
    }

    private Task<IReadOnlyList<T>> All<T>(IEnumerable<T> source) { lock (_gate) return Task.FromResult<IReadOnlyList<T>>(source.ToList()); }

    public Task UpsertDepartmentsAsync(IEnumerable<HrDepartment> items, CancellationToken ct = default) => Put(_departments, items, x => x.Id);
    public Task<IReadOnlyList<HrDepartment>> DepartmentsAsync(CancellationToken ct = default) => All(_departments.Values);
    public Task UpsertJobsAsync(IEnumerable<HrJob> items, CancellationToken ct = default) => Put(_jobs, items, x => x.Id);
    public Task<IReadOnlyList<HrJob>> JobsAsync(CancellationToken ct = default) => All(_jobs.Values);
    public Task UpsertEmployeesAsync(IEnumerable<HrEmployee> items, CancellationToken ct = default) => Put(_employees, items, x => x.Ref);
    public Task<IReadOnlyList<HrEmployee>> EmployeesAsync(CancellationToken ct = default) => All(_employees.Values);
    public Task AddEnvMovesAsync(IEnumerable<HrEnvMove> items, CancellationToken ct = default)
    {
        lock (_gate) foreach (var m in items) if (!_moves.Contains(m)) _moves.Add(m);
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<HrEnvMove>> EnvMovesAsync(CancellationToken ct = default) => All(_moves);
    public Task UpsertKpisAsync(IEnumerable<HrKpi> items, CancellationToken ct = default) => Put(_kpis, items, x => x.Id);
    public Task<IReadOnlyList<HrKpi>> KpisAsync(CancellationToken ct = default) => All(_kpis.Values);
    public Task UpsertScoresAsync(IEnumerable<HrKpiScore> items, CancellationToken ct = default) => Put(_scores, items, x => (x.EmployeeRef, x.KpiId, x.Period));
    public Task<IReadOnlyList<HrKpiScore>> ScoresAsync(CancellationToken ct = default) => All(_scores.Values);
    public Task UpsertSkillTargetsAsync(IEnumerable<HrSkillTarget> items, CancellationToken ct = default) => Put(_targets, items, x => (x.JobId, x.SkillId));
    public Task<IReadOnlyList<HrSkillTarget>> SkillTargetsAsync(CancellationToken ct = default) => All(_targets.Values);
    public Task UpsertEmployeeSkillsAsync(IEnumerable<HrEmployeeSkill> items, CancellationToken ct = default) => Put(_skills, items, x => (x.EmployeeRef, x.SkillId));
    public Task<IReadOnlyList<HrEmployeeSkill>> EmployeeSkillsAsync(CancellationToken ct = default) => All(_skills.Values);
    public Task UpsertEventsAsync(IEnumerable<HrEvent> items, CancellationToken ct = default) => Put(_events, items, x => (x.RecordId, x.Area, x.EventId));
    public Task<IReadOnlyList<HrEvent>> EventsAsync(CancellationToken ct = default) => All(_events.Values);
    public Task<IReadOnlyList<HrSlaRule>> RulesAsync(CancellationToken ct = default) => All(_rules.Values);
    public Task<HrSlaRule?> GetRuleAsync(string id, CancellationToken ct = default) { lock (_gate) return Task.FromResult(_rules.GetValueOrDefault(id)); }
    public Task SaveRuleAsync(HrSlaRule rule, CancellationToken ct = default) { lock (_gate) _rules[rule.Id] = rule; return Task.CompletedTask; }
    public Task ReplaceResultsAsync(string ruleId, IEnumerable<HrSlaResult> items, CancellationToken ct = default) { lock (_gate) _results[ruleId] = items.ToList(); return Task.CompletedTask; }
    public Task<IReadOnlyList<HrSlaResult>> ResultsAsync(CancellationToken ct = default) => All(_results.Values.SelectMany(x => x));
    public Task UpsertCyclesAsync(IEnumerable<HrAppraisalCycle> items, CancellationToken ct = default) => Put(_cycles, items, x => x.Id);
    public Task<IReadOnlyList<HrAppraisalCycle>> CyclesAsync(CancellationToken ct = default) => All(_cycles.Values);
    public Task UpsertAppraisalsAsync(IEnumerable<HrAppraisal> items, CancellationToken ct = default) => Put(_appraisals, items, x => (x.EmployeeRef, x.CycleId));
    public Task<IReadOnlyList<HrAppraisal>> AppraisalsAsync(CancellationToken ct = default) => All(_appraisals.Values);
    public Task UpsertCasesAsync(IEnumerable<HrLifecycleCase> items, CancellationToken ct = default) => Put(_cases, items, x => x.Id);
    public Task<IReadOnlyList<HrLifecycleCase>> CasesAsync(CancellationToken ct = default) => All(_cases.Values);
    public Task UpsertStepsAsync(IEnumerable<HrLifecycleStep> items, CancellationToken ct = default) => Put(_steps, items, x => (x.CaseId, x.StepId));
    public Task<IReadOnlyList<HrLifecycleStep>> StepsAsync(CancellationToken ct = default) => All(_steps.Values);
    public Task ReplacePersonasAsync(IEnumerable<HrPersonaRow> items, CancellationToken ct = default) { lock (_gate) _personas = items.ToList(); return Task.CompletedTask; }
    public Task<IReadOnlyList<HrPersonaRow>> PersonasAsync(CancellationToken ct = default) => All(_personas);
    public Task RecordSyncAsync(string model, string label, int count, DateTimeOffset at, CancellationToken ct = default) { lock (_gate) _sync[model] = new HrSyncEntry(model, label, count, at); return Task.CompletedTask; }
    public Task<IReadOnlyList<HrSyncEntry>> SyncLogAsync(CancellationToken ct = default) => All(_sync.Values);
    public Task AddUploadAsync(HrKpiUpload upload, byte[]? file, CancellationToken ct = default)
    {
        lock (_gate) { _uploads.Add(upload); if (file is not null) Files[upload.Id] = file; }
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<HrKpiUpload>> UploadsAsync(CancellationToken ct = default) => All(_uploads);
}
