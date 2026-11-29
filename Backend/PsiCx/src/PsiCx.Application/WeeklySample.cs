using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PsiCx.Domain;
using PsiCx.Rules;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

/// <summary>
/// One output of the AI team in the weekly sample. Item is the whole row in the screens' shape (WeeklySampleItem in types/v40.ts: the card,
/// what it saw, what it produced, the record behind it); the server keeps the verdict fields beside it and writes them into the row it returns.
/// </summary>
public sealed record WeeklySampleRow(string Id, string Week, int Agent, string Check, string Reader, Bi Text, bool? Verdict, DateTimeOffset? JudgedAt, string? JudgedBy, JsonElement Item);

public interface IWeeklySampleStore
{
    Task<IReadOnlyList<WeeklySampleRow>> WeekAsync(string week, CancellationToken ct = default);
    Task<WeeklySampleRow?> GetAsync(string id, CancellationToken ct = default);
    Task SaveAsync(IReadOnlyList<WeeklySampleRow> rows, CancellationToken ct = default);
    Task<IReadOnlyList<SupervisorTest>> TestsAsync(CancellationToken ct = default);
    Task ReplaceTestsAsync(IReadOnlyList<SupervisorTest> tests, CancellationToken ct = default);
}

public sealed record WeeklySampleView(string Week, string Due, IReadOnlyList<JsonElement> Items, IReadOnlyList<SupervisorTest> Tests);

/// <summary>
/// The weekly sample of the AI team's work (decided 18 Nov; v42.1 split by reader). The AI supervisor's sample arrives once a week
/// (POST /weekly-sample/import; the agents are external, so until they run the sample is the one the screens kept). The CX team reads the
/// content rows, the Internal Audit and Marketing Lead the audit rows (routing, access, targeting). A "wrong" lowers that agent's pass rate
/// and becomes a supervisor test; a changed verdict gives it back. Rows carry ids and titles, never a customer name. [Proposed] who judges.
/// </summary>
public sealed class WeeklySampleService(IWeeklySampleStore store, AuditService audit, IClock clock)
{
    public const string Page = "/settings/weekly-sample";
    private static readonly TimeSpan Gulf = TimeSpan.FromHours(4);

    public static bool CanJudge(RoleId r) => r is RoleId.Cxmgr or RoleId.Cxteam or RoleId.Auditmkt;
    public static string ReaderOf(RoleId r) => r == RoleId.Auditmkt ? "audit" : "cx";
    private static bool CanRead(RoleId r) => CanJudge(r) || PageAccess.CanOpenPage(r, Page);

    /// <summary>ISO week of the Gulf-time day, e.g. 2026-W48.</summary>
    public static string WeekOf(DateTimeOffset t)
    {
        var d = (t + Gulf).UtcDateTime;
        return $"{ISOWeek.GetYear(d)}-W{ISOWeek.GetWeekOfYear(d):00}";
    }

    /// <summary>Due every Thursday of the week [Proposed].</summary>
    public static string DueOf(string week)
    {
        var parts = week.Split("-W");
        var monday = ISOWeek.ToDateTime(int.Parse(parts[0]), int.Parse(parts[1]), DayOfWeek.Monday);
        return DateOnly.FromDateTime(monday.AddDays(3)).ToString("yyyy-MM-dd");
    }

    private static JsonElement Render(WeeklySampleRow r)
    {
        var o = JsonNode.Parse(r.Item.GetRawText())!.AsObject();
        o["verdict"] = r.Verdict is { } v ? JsonValue.Create(v) : null;
        if (r.JudgedAt is { } at) o["judgedAt"] = at.ToString("o"); else o.Remove("judgedAt");
        return JsonSerializer.SerializeToElement(o);
    }

    /// <summary>This week's rows (every reader: the pass rates count all of them; the page shows each reader their part) and the supervisor tests.</summary>
    public async Task<ServiceResult<WeeklySampleView>> CurrentAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<WeeklySampleView>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CanRead(actor.Role)) return ServiceResult<WeeklySampleView>.Fail(Failure.Forbidden, "The weekly sample is not open to this role.");
        var week = WeekOf(clock.UtcNow);
        var rows = await store.WeekAsync(week, ct);
        return ServiceResult<WeeklySampleView>.Ok(new WeeklySampleView(week, DueOf(week), rows.Select(Render).ToList(), await store.TestsAsync(ct)));
    }

    /// <summary>Right or wrong on one output, by a reader of that part [Proposed]. Re-syncs the supervisor tests. Returns the row and the tests.</summary>
    public async Task<ServiceResult<WeeklySampleView>> JudgeAsync(Actor? actor, string id, bool right, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<WeeklySampleView>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CanJudge(actor.Role)) return ServiceResult<WeeklySampleView>.Fail(Failure.Forbidden, "This role does not judge the sample.");
        var row = await store.GetAsync(id, ct);
        if (row is null) return ServiceResult<WeeklySampleView>.Fail(Failure.NotFound, "No such sample row.");
        if (row.Week != WeekOf(clock.UtcNow)) return ServiceResult<WeeklySampleView>.Fail(Failure.Conflict, "This row belongs to an earlier week.");
        if (row.Reader != ReaderOf(actor.Role) && actor.Role != RoleId.Cxmgr)
            return ServiceResult<WeeklySampleView>.Fail(Failure.Forbidden, row.Reader == "audit" ? "This row is the Internal Audit and Marketing Lead's to judge." : "This row is the CX team's to judge.");
        var now = clock.UtcNow;
        var next = row with { Verdict = right, JudgedAt = now, JudgedBy = actor.UserId };
        await store.SaveAsync([next], ct);
        var week = await store.WeekAsync(row.Week, ct);
        var tests = PassRate.SyncTests(week.Select(r => new SampleVerdict(r.Id, r.Agent, r.Verdict, r.Text, r.JudgedAt?.UtcDateTime)), await store.TestsAsync(ct), now.UtcDateTime);
        await store.ReplaceTestsAsync(tests, ct);
        await audit.RecordAsync(actor, AuditKind.Action, new Bi($"Weekly sample: marked {row.Id} (Agent {row.Agent}) {(right ? "right" : "wrong")}", $"العينة الأسبوعية: عُلّم {row.Id} (الوكيل {row.Agent}) {(right ? "صح" : "خطأ")}"), Page, ct);
        return ServiceResult<WeeklySampleView>.Ok(new WeeklySampleView(row.Week, DueOf(row.Week), [Render(next)], tests));
    }

    /// <summary>Pass rate per agent this week: base figures given by the caller (the agents' sample figure), current after the "wrong" verdicts.</summary>
    public async Task<ServiceResult<IReadOnlyList<AgentPassRate>>> PassRatesAsync(Actor? actor, IReadOnlyDictionary<int, int?> baseRates, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<IReadOnlyList<AgentPassRate>>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CanRead(actor.Role)) return ServiceResult<IReadOnlyList<AgentPassRate>>.Fail(Failure.Forbidden, "The weekly sample is not open to this role.");
        var rows = await store.WeekAsync(WeekOf(clock.UtcNow), ct);
        return ServiceResult<IReadOnlyList<AgentPassRate>>.Ok(PassRate.PerAgent(rows.Select(r => new SampleVerdict(r.Id, r.Agent, r.Verdict, r.Text)), baseRates));
    }

    /// <summary>
    /// This week's sample, from the AI supervisor (or, until the agents run, the sample the screens kept). CX manager. Refused once any row of
    /// the week has a verdict, so a judged week is never overwritten. [Proposed]
    /// </summary>
    public async Task<ServiceResult<int>> ImportAsync(Actor? actor, IReadOnlyList<JsonElement> items, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<int>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role != RoleId.Cxmgr) return ServiceResult<int>.Fail(Failure.Forbidden, "The CX manager loads the weekly sample.");
        var week = WeekOf(clock.UtcNow);
        var current = await store.WeekAsync(week, ct);
        if (current.Any(r => r.Verdict is not null)) return ServiceResult<int>.Fail(Failure.Conflict, "This week's sample is already being judged.");
        var rows = new List<WeeklySampleRow>();
        foreach (var it in items)
        {
            if (it.ValueKind != JsonValueKind.Object) return ServiceResult<int>.Fail(Failure.Invalid, "Every row is an object.");
            string? S(string n) => it.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var id = S("id");
            var check = S("check");
            var reader = S("reader") ?? (check is "routing" or "access" or "targeting" ? "audit" : "cx");
            if (id is null || check is null || !it.TryGetProperty("agent", out var ag) || !ag.TryGetInt32(out var agent) || agent is < 1 or > 10)
                return ServiceResult<int>.Fail(Failure.Invalid, "Every row has an id, a check and an agent 1 to 10.");
            var text = it.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.Object
                ? new Bi(t.TryGetProperty("en", out var en) ? en.GetString() ?? "" : "", t.TryGetProperty("ar", out var ar) ? ar.GetString() ?? "" : "") : new Bi("", "");
            bool? verdict = it.TryGetProperty("verdict", out var vd) && vd.ValueKind is JsonValueKind.True or JsonValueKind.False ? vd.GetBoolean() : null;
            rows.Add(new WeeklySampleRow(id, week, agent, check, reader, text, verdict, verdict is null ? null : clock.UtcNow, verdict is null ? null : actor.UserId, it.Clone()));
        }
        if (rows.Select(r => r.Id).Distinct().Count() != rows.Count) return ServiceResult<int>.Fail(Failure.Invalid, "Row ids must be unique.");
        await store.SaveAsync(rows, ct);
        await store.ReplaceTestsAsync(PassRate.SyncTests(rows.Select(r => new SampleVerdict(r.Id, r.Agent, r.Verdict, r.Text, r.JudgedAt?.UtcDateTime)), await store.TestsAsync(ct), clock.UtcNow.UtcDateTime), ct);
        return ServiceResult<int>.Ok(rows.Count);
    }
}
