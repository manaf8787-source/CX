using PsiCx.Domain;

namespace PsiCx.Rules;

/// <summary>One event of the catalog an SLA rule may start or stop on. Area null = any area ("cancelled").</summary>
public sealed record HrEventDef(SlaArea? Area, string Id, string OdooSource);

public static class HrEventCatalog
{
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<HrEventDef> All =
    [
        new(SlaArea.Ivr, "received", "IVR call time"), new(SlaArea.Ivr, "first_attempt", "First callback attempt"),
        new(SlaArea.Ivr, "reached", "First successful callback"), new(SlaArea.Ivr, "closed", "IVR record closed"),
        new(SlaArea.Recruitment, "vacancy_approved", "Vacancy approved"), new(SlaArea.Recruitment, "applied", "hr.applicant create_date"),
        new(SlaArea.Recruitment, "screening", "stage_id change"), new(SlaArea.Recruitment, "interview", "stage_id change"),
        new(SlaArea.Recruitment, "offer", "stage_id change"), new(SlaArea.Recruitment, "hired", "Hired stage"),
        new(SlaArea.Onboarding, "joined", "First contract date"), new(SlaArea.Onboarding, "accounts_ready", "Accounts activity done"),
        new(SlaArea.Onboarding, "documents_complete", "Documents activity done"), new(SlaArea.Onboarding, "onboarding_done", "Last activity of the plan"),
        new(SlaArea.Exit, "resigned", "Resignation"), new(SlaArea.Exit, "last_day", "departure_date"),
        new(SlaArea.Exit, "access_removed", "CRM, My Leads and Avaya access removed"), new(SlaArea.Exit, "exit_done", "Exit plan done"),
        new(SlaArea.Requests, "submitted", "Request submitted"), new(SlaArea.Requests, "approved", "Request approved"), new(SlaArea.Requests, "closed", "Request closed"),
        new(null, Cancelled, "Refused, withdrawn or cancelled"),
    ];

    public static IEnumerable<HrEventDef> For(SlaArea area) => All.Where(e => e.Area == area || e.Area is null);

    public static bool Valid(SlaArea area, string id) => For(area).Any(e => e.Id == id);
}

/// <summary>The SLA engine (spec 3.3, same as utils/hrSla.ts): working time Monday to Friday in Gulf time, status per record, summary per rule.</summary>
public static class HrSla
{
    public static IReadOnlyList<string> Validate(HrSlaRuleInput r)
    {
        var p = new List<string>();
        if (string.IsNullOrWhiteSpace(r.NameEn) || string.IsNullOrWhiteSpace(r.NameAr)) p.Add("The rule needs a name in English and in Arabic.");
        if (!HrEventCatalog.Valid(r.Area, r.StartEvent ?? "")) p.Add($"'{r.StartEvent}' is not a start event of this area.");
        if (!HrEventCatalog.Valid(r.Area, r.EndEvent ?? "")) p.Add($"'{r.EndEvent}' is not an end event of this area.");
        if (r.StartEvent == r.EndEvent) p.Add("The start and the end event must differ.");
        if (r.StartEvent == HrEventCatalog.Cancelled || r.EndEvent == HrEventCatalog.Cancelled) p.Add("A rule cannot start or stop on a cancellation.");
        if (r.Target <= 0) p.Add("The target must be above zero.");
        if (r.WarnPct is < 1 or > 100) p.Add("The warning share is between 1 and 100.");
        if (r.RequestTypes is { Count: > 0 } && r.Area != SlaArea.Requests) p.Add("Request types only apply to the requests area.");
        return p;
    }

    /// <summary>Working hours between two Gulf wall-clock times, counting only working days of the calendar (the whole day, 24 hours).</summary>
    public static decimal WorkingHoursBetween(DateTime from, DateTime to, WorkCalendar? cal = null)
    {
        if (to <= from) return 0;
        double total = 0;
        var guard = 0;
        for (var d = from.Date; d <= to.Date && guard < 5000; d = d.AddDays(1), guard++)
        {
            if (!WorkingDays.IsWorkingDay(d, cal)) continue;
            var s = d == from.Date ? from : d;
            var e = d == to.Date ? to : d.AddDays(1);
            total += (e - s).TotalHours;
        }
        return (decimal)total;
    }

    /// <summary>Elapsed time in the rule's unit: hours, or working hours divided by 24 for working days.</summary>
    public static decimal Elapsed(DateTime startWall, DateTime endWall, SlaUnit unit, WorkCalendar? cal = null)
    {
        var h = WorkingHoursBetween(startWall, endWall, cal);
        return Math.Round(unit == SlaUnit.Hours ? h : h / 24m, 2);
    }

    private static DateTime Wall(DateTimeOffset utc) => DateTime.SpecifyKind(utc.UtcDateTime + TimeSpan.FromHours(4), DateTimeKind.Unspecified);

    public static IReadOnlyList<HrSlaResult> Evaluate(HrSlaRule rule, IEnumerable<HrEvent> events, DateTimeOffset now, WorkCalendar? cal = null)
    {
        var results = new List<HrSlaResult>();
        foreach (var g in events.Where(e => e.Area == rule.Area).GroupBy(e => e.RecordId))
        {
            var list = g.ToList();
            var env = list.OrderBy(e => e.At).First().EnvId;
            var type = list.Select(e => e.Type).FirstOrDefault(t => t is not null);
            if (rule.Envs.Count > 0 && !rule.Envs.Contains(env)) continue;
            if (rule.RequestTypes.Count > 0 && (type is null || !rule.RequestTypes.Contains(type))) continue;
            var starts = list.Where(e => e.EventId == rule.StartEvent).Select(e => e.At).ToList();
            if (starts.Count == 0) continue;
            var start = starts.Min();
            var ends = list.Where(e => e.EventId == rule.EndEvent && e.At >= start).Select(e => e.At).ToList();
            DateTimeOffset? end = ends.Count > 0 ? ends.Min() : null;
            var cancelled = list.Any(e => e.EventId == HrEventCatalog.Cancelled);
            if (cancelled && end is null) continue;
            var value = Elapsed(Wall(start), Wall(end ?? now), rule.Unit, cal);
            SlaStatus status;
            if (end is not null) status = value <= rule.Target ? SlaStatus.Met : SlaStatus.Breached;
            else if (value > rule.Target) status = SlaStatus.Overdue;
            else if (value >= rule.Target * rule.WarnPct / 100m) status = SlaStatus.AtRisk;
            else status = SlaStatus.OnTrack;
            results.Add(new HrSlaResult(rule.Id, rule.Version, g.Key, env, rule.Area, type, status, value, end, now));
        }
        return results;
    }

    public sealed record Summary(
        string RuleId, int Total, int Met, int Breached, int AtRisk, int Overdue, int OnTrack, double? CompliancePct, decimal? MedianClosed);

    /// <summary>A closed record counts in the period it closed (on or after <paramref name="since"/>); open records always count.</summary>
    public static Summary Summarize(string ruleId, IEnumerable<HrSlaResult> results, DateTimeOffset? since)
    {
        var inPeriod = results.Where(r => r.ClosedAt is null || since is null || r.ClosedAt >= since).ToList();
        int Count(SlaStatus s) => inPeriod.Count(r => r.Status == s);
        int met = Count(SlaStatus.Met), breached = Count(SlaStatus.Breached);
        var closed = inPeriod.Where(r => r.ClosedAt is not null).Select(r => r.Value).OrderBy(v => v).ToList();
        decimal? median = closed.Count == 0 ? null : closed.Count % 2 == 1 ? closed[closed.Count / 2] : Math.Round((closed[closed.Count / 2 - 1] + closed[closed.Count / 2]) / 2m, 2);
        double? compliance = met + breached == 0 ? null : Math.Round(100.0 * met / (met + breached), 1);
        return new Summary(ruleId, inPeriod.Count, met, breached, Count(SlaStatus.AtRisk), Count(SlaStatus.Overdue), Count(SlaStatus.OnTrack), compliance, median);
    }

    /// <summary>The records that need attention (breached, overdue, at risk), worst first: breached and overdue before at risk, then by how far past the target.</summary>
    public static IReadOnlyList<HrSlaResult> Attention(HrSlaRule rule, IEnumerable<HrSlaResult> results, DateTimeOffset? since) =>
        results.Where(r => (r.ClosedAt is null || since is null || r.ClosedAt >= since) && r.Status is SlaStatus.Breached or SlaStatus.Overdue or SlaStatus.AtRisk)
            .OrderBy(r => r.Status == SlaStatus.AtRisk ? 1 : 0).ThenByDescending(r => r.Value / rule.Target).ToList();
}

public static class HrKpiScoring
{
    public const decimal Cap = 120m;
    public const decimal BelowPct = 80m;

    /// <summary>Actual against target as a percentage, capped at 120. For a lower-is-better KPI the ratio is turned over. [Proposed] formula; null when there is no usable target.</summary>
    public static decimal? Score(decimal actual, decimal? target, bool higherIsBetter)
    {
        if (target is null or <= 0) return null;
        decimal raw = higherIsBetter ? actual / target.Value * 100m : actual <= 0 ? Cap : target.Value / actual * 100m;
        return Math.Round(Math.Min(raw, Cap), 1);
    }

    /// <summary>The weights of a job's KPIs must add up to 100; the problem text when they do not.</summary>
    public static string? WeightProblem(int jobId, IEnumerable<HrKpi> kpis)
    {
        var list = kpis.Where(k => k.JobId == jobId).ToList();
        if (list.Count == 0) return null;
        var sum = list.Sum(k => k.Weight);
        return Math.Abs(sum - 100m) < 0.01m ? null : $"The KPI weights of job {jobId} add up to {sum:0.##}, not 100.";
    }
}

/// <summary>Thresholds of the persona rules: high 90, gap 80, low 70, trend ±8, skills 100 (spec 12.4). Setting hr_persona_thresholds, edited by the HR director and the admins.</summary>
public sealed record PersonaThresholds(decimal High = 90, decimal Gap = 80, decimal Low = 70, decimal Trend = 8, decimal Skills = 100);

public sealed record PersonaResult(string PersonaId, string ActionId, decimal? Results, decimal? Skills, decimal? Trend);

/// <summary>Employee personas (spec 8): a performance pattern from work data only, first match wins. Same logic as utils/employeePersona.ts.</summary>
public static class HrPersonas
{
    public const string NotEnoughData = "not_enough_data", Star = "star_performer", NeedsSupport = "needs_support", Rising = "rising",
        Slipping = "slipping", ResultsDriven = "results_driven", RelationshipBuilder = "relationship_builder", Steady = "steady";

    public static readonly IReadOnlyList<string> Ids = [NotEnoughData, Star, NeedsSupport, Rising, Slipping, ResultsDriven, RelationshipBuilder, Steady];

    public const int Periods = 3;

    /// <summary>Results: the average, over the last three periods that have data, of each period's average of the quantitative KPI scores (each capped at 100). Trend: last period minus first.</summary>
    public static (decimal? Results, decimal? Trend) Signals(IEnumerable<(string Period, HrKpiType Type, decimal Score)> scores)
    {
        var perPeriod = scores.Where(s => s.Type == HrKpiType.Quantitative).GroupBy(s => s.Period).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Average(s => Math.Min(s.Score, 100m))).TakeLast(Periods).ToList();
        if (perPeriod.Count == 0) return (null, null);
        return (Math.Round(perPeriod.Average(), 1), perPeriod.Count >= 2 ? Math.Round(perPeriod[^1] - perPeriod[0], 1) : null);
    }

    /// <summary>Skills: the average of level ÷ the job's target level × 100 over the skills the job needs; a skill the employee has no level for counts as 0. [Proposed]</summary>
    public static decimal? SkillsSignal(IEnumerable<(int Level, int Target)> skills)
    {
        var l = skills.Where(s => s.Target > 0).ToList();
        return l.Count == 0 ? null : Math.Round(l.Average(s => (decimal)s.Level / s.Target * 100m), 1);
    }

    public static PersonaResult Classify(decimal? results, decimal? skills, decimal? trend, PersonaThresholds? t = null)
    {
        t ??= new PersonaThresholds();
        PersonaResult R(string id, string action) => new(id, action, results, skills, trend);
        if (results is null) return R(NotEnoughData, "record_kpis");
        if (results >= t.High && (skills is null || skills >= t.Skills)) return R(Star, "recognise");
        if (results < t.Low && (skills is null || skills < t.Skills)) return R(NeedsSupport, "development_plan");
        if (trend is { } up && up >= t.Trend) return R(Rising, "acknowledge");
        if (trend is { } down && down <= -t.Trend) return R(Slipping, "manager_check_in");
        if (results >= t.High) return R(ResultsDriven, "soft_skills_coaching");
        if (skills is { } s && s >= t.Skills && results < t.Gap) return R(RelationshipBuilder, "conversion_coaching");
        return R(Steady, "normal_appraisal");
    }
}

/// <summary>Onboarding and exit steps (spec 9): the catalog, and the cases past their key date with a customer-impact step still open.</summary>
public sealed record HrStepDef(LifecycleKind Kind, string Id, LifecycleOwner Owner, bool CustomerImpact);

public static class HrLifecycle
{
    public static readonly IReadOnlyList<HrStepDef> Catalog =
    [
        new(LifecycleKind.Onboarding, "contract_signed", LifecycleOwner.Hr, false), new(LifecycleKind.Onboarding, "accounts", LifecycleOwner.It, true),
        new(LifecycleKind.Onboarding, "documents", LifecycleOwner.Hr, false), new(LifecycleKind.Onboarding, "induction_training", LifecycleOwner.Manager, true),
        new(LifecycleKind.Onboarding, "probation_goals", LifecycleOwner.Manager, false),
        new(LifecycleKind.Exit, "resignation_accepted", LifecycleOwner.Hr, false), new(LifecycleKind.Exit, "handover", LifecycleOwner.Manager, true),
        new(LifecycleKind.Exit, "access_removed", LifecycleOwner.It, true), new(LifecycleKind.Exit, "clearance", LifecycleOwner.Finance, false),
        new(LifecycleKind.Exit, "exit_interview", LifecycleOwner.Hr, false),
    ];

    /// <summary>Past the key date (Gulf day) with at least one customer-impact step not done.</summary>
    public static bool Late(HrLifecycleCase c, IEnumerable<HrLifecycleStep> steps, DateOnly todayGulf) =>
        c.KeyDate < todayGulf && steps.Any(s => s.CaseId == c.Id && s.CustomerImpact && s.DoneOn is null);
}
