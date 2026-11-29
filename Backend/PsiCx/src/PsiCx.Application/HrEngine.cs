using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

/// <summary>What runs after a sync or a rule change: SLA results and personas are stored so the page reads, not computes.</summary>
public sealed class HrEngine(IHrStore store, IHrConfigSource config, IRulesSource rules, IClock clock)
{
    /// <summary>Evaluates one rule, or every active rule, against all events. A rule change re-evaluates all records of that rule; history follows the current rule.</summary>
    public async Task<int> ReevaluateAsync(string? ruleId = null, CancellationToken ct = default)
    {
        var cal = (await rules.RulesAsync(ct)).Calendar;
        var events = await store.EventsAsync(ct);
        var now = clock.UtcNow;
        var n = 0;
        foreach (var r in (await store.RulesAsync(ct)).Where(r => r.Active && (ruleId is null || r.Id == ruleId)))
        {
            await store.ReplaceResultsAsync(r.Id, HrSla.Evaluate(r, events, now, cal), ct);
            n++;
        }
        return n;
    }

    public async Task<int> RecomputePersonasAsync(CancellationToken ct = default)
    {
        var cfg = await config.CurrentAsync(ct);
        var kpis = (await store.KpisAsync(ct)).ToDictionary(k => k.Id);
        var scores = (await store.ScoresAsync(ct)).ToLookup(s => s.EmployeeRef);
        var targets = (await store.SkillTargetsAsync(ct)).ToLookup(t => t.JobId);
        var have = (await store.EmployeeSkillsAsync(ct)).ToLookup(s => s.EmployeeRef);
        var now = clock.UtcNow;
        var rows = new List<HrPersonaRow>();
        foreach (var e in (await store.EmployeesAsync(ct)).Where(e => e.Active))
        {
            var (results, trend) = HrPersonas.Signals(scores[e.Ref].Where(s => kpis.TryGetValue(s.KpiId, out var k) && k.JobId == e.JobId).Select(s => (s.Period, kpis[s.KpiId].Type, s.Score)));
            var levels = have[e.Ref].ToDictionary(s => s.SkillId, s => s.Level);
            var skills = HrPersonas.SkillsSignal(targets[e.JobId].Select(t => (levels.GetValueOrDefault(t.SkillId), t.Level)));
            var p = HrPersonas.Classify(results, skills, trend, cfg.Thresholds);
            rows.Add(new HrPersonaRow(e.Ref, p.PersonaId, results, skills, trend, now));
        }
        await store.ReplacePersonasAsync(rows, ct);
        return rows.Count;
    }

    /// <summary>The score the portal keeps: computed from the actual and the KPI target when there is one, otherwise the one Odoo gave (capped at 120).</summary>
    public static decimal ScoreOf(HrKpi kpi, decimal actual, decimal? given) =>
        HrKpiScoring.Score(actual, kpi.Target, kpi.HigherIsBetter) ?? Math.Min(given ?? 0m, HrKpiScoring.Cap);

    /// <summary>The employee's environment on a day: before a move it is the one the move left, after it the one it reached.</summary>
    public static EnvId EnvAt(HrEmployee e, IEnumerable<HrEnvMove> moves, DateOnly day)
    {
        var mine = moves.Where(m => m.EmployeeRef == e.Ref).OrderBy(m => m.On).ToList();
        if (mine.Count == 0) return e.EnvId;
        var last = mine.LastOrDefault(m => m.On <= day);
        return last?.To ?? mine[0].From;
    }
}
