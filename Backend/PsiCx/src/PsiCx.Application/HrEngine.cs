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
        foreach (var r in (await HrSlaDefaults.EnsureAsync(store, clock, ct)).Where(r => r.Active && (ruleId is null || r.Id == ruleId)))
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

/// <summary>
/// 30 Nov: the eleven SLA rules the HR page shows before anyone changes them (DEFAULT_RULES in React-Frontend/src/data/hrSla.ts, same ids).
/// Before, the server started with no rule, so it measured nothing while the page showed eleven. They are written once, as version 1 by
/// "default", the first time the rules are read and none exist; rules are switched off, never deleted, so an empty list means never set.
/// </summary>
public static class HrSlaDefaults
{
    private static HrSlaRule R(string id, string en, string ar, SlaArea area, string start, string end, decimal target, SlaUnit unit, int warn, params string[] types) =>
        new(id, en, ar, area, start, end, target, unit, warn, [], types, true, "default", DateTimeOffset.UnixEpoch, 1);

    public static readonly IReadOnlyList<HrSlaRule> Rules =
    [
        R("sla-ivr", "IVR callback", "معاودة الاتصال لطلبات IVR", SlaArea.Ivr, "received", "reached", 4, SlaUnit.Hours, 75),
        R("sla-ivr-close", "IVR request closed", "إغلاق طلب IVR", SlaArea.Ivr, "received", "closed", 3, SlaUnit.WorkingDays, 80),
        R("sla-tth", "Time to hire", "وقت التوظيف", SlaArea.Recruitment, "applied", "hired", 30, SlaUnit.WorkingDays, 80),
        R("sla-ttf", "Time to fill", "وقت شغل الشاغر", SlaArea.Recruitment, "vacancy_approved", "hired", 45, SlaUnit.WorkingDays, 80),
        R("sla-scr", "Screening done", "إنهاء الفرز", SlaArea.Recruitment, "applied", "interview", 5, SlaUnit.WorkingDays, 80),
        R("sla-acc", "Accounts ready for a new joiner", "جاهزية الحسابات للموظف الجديد", SlaArea.Onboarding, "joined", "accounts_ready", 1, SlaUnit.WorkingDays, 100),
        R("sla-onb", "Onboarding complete", "اكتمال التهيئة", SlaArea.Onboarding, "joined", "onboarding_done", 10, SlaUnit.WorkingDays, 80),
        R("sla-acr", "Access removed on the last day", "إلغاء الصلاحيات في آخر يوم", SlaArea.Exit, "last_day", "access_removed", 8, SlaUnit.Hours, 75),
        R("sla-ext", "Exit complete", "اكتمال إنهاء الخدمة", SlaArea.Exit, "resigned", "exit_done", 35, SlaUnit.WorkingDays, 80),
        R("sla-sal", "Salary certificate delivered", "تسليم شهادة الراتب", SlaArea.Requests, "submitted", "closed", 2, SlaUnit.WorkingDays, 50, "salary_certificate", "letter"),
        R("sla-visa", "Visa or residency processed", "معالجة التأشيرة أو الإقامة", SlaArea.Requests, "submitted", "closed", 10, SlaUnit.WorkingDays, 80, "visa"),
    ];

    /// <summary>The rules, writing the defaults first when there are none.</summary>
    public static async Task<IReadOnlyList<HrSlaRule>> EnsureAsync(IHrStore store, IClock clock, CancellationToken ct = default)
    {
        var all = await store.RulesAsync(ct);
        if (all.Count > 0) return all;
        foreach (var r in Rules) await store.SaveRuleAsync(r with { UpdatedAt = clock.UtcNow }, ct);
        return await store.RulesAsync(ct);
    }
}
