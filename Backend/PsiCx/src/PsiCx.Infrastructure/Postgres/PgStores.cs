using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Infrastructure.Postgres;

// The database versions of every store. Same interfaces as the in-memory ones, so the services and the API do not change.
// All of them are thin: they read and write documents through IDocs. The rules stay in the services.

internal static class PgText
{
    private static readonly JsonSerializerOptions Opts = PsiJson.Create();
    /// <summary>The text an enum has inside the stored JSON (snake_case).</summary>
    public static string Enum<T>(T value) where T : struct, Enum => JsonSerializer.Serialize(value, Opts).Trim('"');
    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd");
    public static string Hash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Opts))));
}

public sealed class PgSettingsStore(IDocs d) : ISettingsStore
{
    private const string T = "psi_settings";
    public async Task<SettingVersion?> CurrentAsync(string key, CancellationToken ct = default) => (await HistoryAsync(key, ct)).LastOrDefault();
    public async Task<IReadOnlyList<SettingVersion>> HistoryAsync(string key, CancellationToken ct = default) => await d.ListAsync<SettingVersion>(T, key, ct);
    public Task<bool> TryAppendAsync(SettingVersion next, CancellationToken ct = default)
        => d.InsertIfGroupCountAsync(T, $"{next.Key}|{next.Version}", next.Key, next, next.Version - 1, ct);
}

public sealed class PgAuditStore(IDocs d) : IAuditStore
{
    private const string T = "psi_audit";
    public async Task AppendAsync(AuditEntry entry, CancellationToken ct = default) => await d.InsertAsync(T, entry.Id, entry, "", ct);

    public async Task<AuditEntry?> LastByUserAsync(string userId, CancellationToken ct = default)
        => (await d.PageAsync<AuditEntry>(T, [new DocFilter("userId", "=", userId)], true, 0, 1, ct)).Items.FirstOrDefault();

    public async Task<AuditPage> QueryAsync(AuditQuery q, CancellationToken ct = default)
    {
        var f = new List<DocFilter>();
        if (q.UserId is not null) f.Add(new("userId", "=", q.UserId));
        if (q.Kind is not null) f.Add(new("kind", "=", PgText.Enum(q.Kind.Value)));
        if (q.From is not null) f.Add(new("at", ">=", q.From.Value.ToString("O"), true));
        if (q.To is not null) f.Add(new("at", "<=", q.To.Value.ToString("O"), true));
        var (items, total) = await d.PageAsync<AuditEntry>(T, f, true, q.Skip, q.Take, ct);
        return new AuditPage(items, total);
    }
}

public sealed class PgUserStore(IDocs d) : IUserStore
{
    private const string T = "psi_users";
    public Task<PortalUser?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<PortalUser>(T, id, ct);
    public Task<PortalUser?> GetByEmailAsync(string email, CancellationToken ct = default) => d.FindAsync<PortalUser>(T, "email", email.Trim().ToLowerInvariant(), ct);
    public Task<PortalUser?> GetByTokenHashAsync(string hash, CancellationToken ct = default) => d.FindAsync<PortalUser>(T, "inviteTokenHash", hash, ct);
    public Task<IReadOnlyList<PortalUser>> ListAsync(CancellationToken ct = default) => d.ListAsync<PortalUser>(T, null, ct);
    // The unique index on the email makes "already taken" a database fact, not a check-then-write race.
    public Task<bool> AddAsync(PortalUser user, CancellationToken ct = default) => d.InsertAsync(T, user.Id, user, "", ct);
    public Task UpdateAsync(PortalUser user, CancellationToken ct = default) => d.UpsertAsync(T, [(user.Id, "", user)], ct);
    public Task RemoveAsync(string id, CancellationToken ct = default) => d.DeleteAsync(T, id, ct);
}

public sealed class PgCustomRoleStore(IDocs d) : ICustomRoleStore
{
    private const string T = "psi_custom_roles";
    public Task<IReadOnlyList<CustomRole>> ListAsync(CancellationToken ct = default) => d.ListAsync<CustomRole>(T, null, ct);
    public Task<CustomRole?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<CustomRole>(T, id, ct);
    public Task UpsertAsync(CustomRole role, CancellationToken ct = default) => d.UpsertAsync(T, [(role.Id, "", role)], ct);
    public Task RemoveAsync(string id, CancellationToken ct = default) => d.DeleteAsync(T, id, ct);
}

public sealed class PgSignalStore(IDocs d) : ISignalStore
{
    private const string T = "psi_signals";
    public Task<bool> AddAsync(Signal signal, CancellationToken ct = default) => d.InsertAsync(T, signal.Id, signal, "", ct);
    public Task<IReadOnlyList<Signal>> ListAsync(CancellationToken ct = default) => d.ListAsync<Signal>(T, null, ct);
}

public sealed class PgFixStore(IDocs d) : IFixStore
{
    private const string T = "psi_fixes";
    public Task<IReadOnlyList<CorrectiveAction>> ListAsync(CancellationToken ct = default) => d.ListAsync<CorrectiveAction>(T, null, ct);
    public Task<CorrectiveAction?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<CorrectiveAction>(T, id, ct);
    public async Task<CorrectiveAction> AddAsync(Func<string, CorrectiveAction> build, CancellationToken ct = default)
    {
        var item = build($"ca-{await d.NextAsync("ca", ct)}");
        await d.InsertAsync(T, item.Id, item, "", ct);
        return item;
    }
    public Task<bool> TryReplaceAsync(CorrectiveAction next, FixStatus expected, CancellationToken ct = default)
        => d.ReplaceIfAsync(T, next.Id, next, "status", PgText.Enum(expected), ct);
    public async Task<int> ImportAsync(IReadOnlyList<CorrectiveAction> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return 0;
        var n = await d.InsertManyIfNewAsync(T, items.Select(i => (i.Id, "", i)).ToList(), ct);
        await d.BumpAsync("ca", items.Max(i => IdNumbers.Tail(i.Id)), ct);
        return n;
    }
}

public sealed class PgInvestigationStore(IDocs d) : IInvestigationStore
{
    private const string T = "psi_investigations";
    public Task<IReadOnlyList<Investigation>> ListAsync(CancellationToken ct = default) => d.ListAsync<Investigation>(T, null, ct);
    public async Task<Investigation> AddAsync(Func<string, Investigation> build, CancellationToken ct = default)
    {
        var item = build($"inv-{await d.NextAsync("inv", ct)}");
        await d.InsertAsync(T, item.Id, item, "", ct);
        return item;
    }
    public Task<Investigation?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<Investigation>(T, id, ct);
    public Task<bool> TryReplaceAsync(Investigation next, InvestigationStatus expected, CancellationToken ct = default)
        => d.ReplaceIfAsync(T, next.Id, next, "status", PgText.Enum(expected), ct);
    public async Task<int> ImportAsync(IReadOnlyList<Investigation> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return 0;
        var n = await d.InsertManyIfNewAsync(T, items.Select(i => (i.Id, "", i)).ToList(), ct);
        await d.BumpAsync("inv", items.Max(i => IdNumbers.Tail(i.Id)), ct);
        return n;
    }
}

public sealed class PgSurveyResponseStore(IDocs d) : ISurveyResponseStore
{
    private const string T = "psi_survey_responses";
    public async Task<SurveyResponse> AddAsync(Func<string, SurveyResponse> build, CancellationToken ct = default)
    {
        var item = build($"sr-{await d.NextAsync("sr", ct)}");
        await d.InsertAsync(T, item.Id, item, "", ct);
        return item;
    }
    public Task<SurveyResponse?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<SurveyResponse>(T, id, ct);
    public Task<IReadOnlyList<SurveyResponse>> ListAsync(CancellationToken ct = default) => d.ListAsync<SurveyResponse>(T, null, ct);
    public async Task<bool> TryReplaceAsync(SurveyResponse next, CancellationToken ct = default)
    {
        if (await d.GetAsync<SurveyResponse>(T, next.Id, ct) is null) return false;
        await d.UpsertAsync(T, [(next.Id, "", next)], ct);
        return true;
    }
    public async Task<int> ImportAsync(IReadOnlyList<SurveyResponse> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return 0;
        var n = await d.InsertManyIfNewAsync(T, items.Select(i => (i.Id, "", i)).ToList(), ct);
        await d.BumpAsync("sr", items.Max(i => IdNumbers.Tail(i.Id)), ct);
        return n;
    }
}

public sealed class PgCallSurveyStore(IDocs d) : ICallSurveyStore
{
    private const string T = "psi_call_surveys";
    public async Task<CallSurveyItem?> AddAsync(string callId, Func<string, CallSurveyItem> build, CancellationToken ct = default)
    {
        var call = callId.Trim();
        if (await d.ListAsync<CallSurveyItem>(T, call, ct) is { Count: > 0 }) return null;
        var item = build($"cs-{await d.NextAsync("cs", ct)}");
        return await d.InsertAsync(T, item.Id, item, call, ct) ? item : null; // the unique index on the call id settles a race
    }
    public async Task<CallSurveyItem?> GetByCallAsync(string callId, CancellationToken ct = default) => (await d.ListAsync<CallSurveyItem>(T, callId.Trim(), ct)).FirstOrDefault();
    public Task<IReadOnlyList<CallSurveyItem>> ListAsync(CancellationToken ct = default) => d.ListAsync<CallSurveyItem>(T, null, ct);
    public Task<bool> TryReplaceAsync(CallSurveyItem next, CallSurveyStatus expected, CancellationToken ct = default)
        => d.ReplaceIfAsync(T, next.Id, next, "status", PgText.Enum(expected), ct);
}

public sealed class PgGiftStore(IDocs d) : IGiftStore
{
    public Task<IReadOnlyList<GiftItem>> ItemsAsync(CancellationToken ct = default) => d.ListAsync<GiftItem>("psi_gift_items", null, ct);
    public async Task<GiftItem> AddItemAsync(Func<string, GiftItem> build, CancellationToken ct = default)
    { var x = build($"gi-{await d.NextAsync("gi", ct)}"); await d.InsertAsync("psi_gift_items", x.Id, x, "", ct); return x; }
    public Task<IReadOnlyList<StockMove>> MovesAsync(CancellationToken ct = default) => d.ListAsync<StockMove>("psi_stock_moves", null, ct);
    public async Task<StockMove> AddMoveAsync(Func<string, StockMove> build, CancellationToken ct = default)
    { var x = build($"sm-{await d.NextAsync("sm", ct)}"); await d.InsertAsync("psi_stock_moves", x.Id, x, "", ct); return x; }
    public Task<IReadOnlyList<Gift>> GiftsAsync(CancellationToken ct = default) => d.ListAsync<Gift>("psi_gifts", null, ct);
    public Task<Gift?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<Gift>("psi_gifts", id, ct);
    public async Task<Gift> AddAsync(Func<string, Gift> build, CancellationToken ct = default)
    { var x = build($"gf-{await d.NextAsync("gf", ct)}"); await d.InsertAsync("psi_gifts", x.Id, x, "", ct); return x; }
    public Task<bool> TryReplaceAsync(Gift next, GiftStatus expected, CancellationToken ct = default)
        => d.ReplaceIfAsync("psi_gifts", next.Id, next, "status", PgText.Enum(expected), ct);
    public Task UpdateItemAsync(GiftItem item, CancellationToken ct = default) => d.UpsertAsync("psi_gift_items", [(item.Id, "", item)], ct);
    public Task<bool> AddExactAsync(Gift gift, CancellationToken ct = default) => d.InsertAsync("psi_gifts", gift.Id, gift, "", ct);
    public async Task ImportAsync(IReadOnlyList<GiftItem> items, IReadOnlyList<StockMove> moves, IReadOnlyList<Gift> gifts, CancellationToken ct = default)
    {
        if (items.Count > 0) { await d.InsertManyIfNewAsync("psi_gift_items", items.Select(x => (x.Id, "", x)).ToList(), ct); await d.BumpAsync("gi", items.Max(x => IdNumbers.Tail(x.Id)), ct); }
        if (moves.Count > 0) { await d.InsertManyIfNewAsync("psi_stock_moves", moves.Select(x => (x.Id, "", x)).ToList(), ct); await d.BumpAsync("sm", moves.Max(x => IdNumbers.Tail(x.Id)), ct); }
        if (gifts.Count > 0) { await d.InsertManyIfNewAsync("psi_gifts", gifts.Select(x => (x.Id, "", x)).ToList(), ct); await d.BumpAsync("gf", gifts.Max(x => IdNumbers.Tail(x.Id)), ct); }
    }
}

public sealed class PgAiCallStore(IDocs d) : IAiCallStore
{
    private const string Rows = "psi_ai_daily_rows", Extras = "psi_ai_daily_extras", Camps = "psi_ai_campaigns", Events = "psi_ai_events", Meta = "psi_meta";

    public async Task ReplaceDailyAsync(DateOnly from, DateOnly to, IReadOnlyList<AiCallDailyRow> rows, IReadOnlyList<AiCallDailyExtra> extras, DateTimeOffset refreshedAt, CancellationToken ct = default)
    {
        var a = PgText.Day(from); var b = PgText.Day(to);
        await d.ReplaceRangeAsync(Rows, a, b, rows.Select(r => (Guid.NewGuid().ToString("N"), PgText.Day(r.Date), r)).ToList(), ct);
        await d.ReplaceRangeAsync(Extras, a, b, extras.Select(x => (Guid.NewGuid().ToString("N"), PgText.Day(x.Date), x)).ToList(), ct);
        await d.UpsertAsync(Meta, [("ai_refreshed", "", refreshedAt)], ct);
    }

    public async Task UpsertCampaignsAsync(IReadOnlyList<AiCampaignTotals> campaigns, DateTimeOffset refreshedAt, CancellationToken ct = default)
    {
        await d.UpsertAsync(Camps, campaigns.Select(c => ($"{c.EnvId}|{c.Campaign}", "", c)).ToList(), ct);
        await d.UpsertAsync(Meta, [("ai_refreshed", "", refreshedAt)], ct);
    }

    public Task<IReadOnlyList<AiCallDailyRow>> RowsAsync(CancellationToken ct = default) => d.ListAsync<AiCallDailyRow>(Rows, null, ct);
    public Task<IReadOnlyList<AiCallDailyExtra>> ExtrasAsync(CancellationToken ct = default) => d.ListAsync<AiCallDailyExtra>(Extras, null, ct);
    public Task<IReadOnlyList<AiCampaignTotals>> CampaignsAsync(CancellationToken ct = default) => d.ListAsync<AiCampaignTotals>(Camps, null, ct);
    public async Task<DateTimeOffset?> LastRefreshAsync(CancellationToken ct = default) => await d.GetAsync<DateTimeOffset?>(Meta, "ai_refreshed", ct);

    public async Task<AiCallEvent?> AddEventAsync(string callId, Func<string, AiCallEvent> build, CancellationToken ct = default)
    {
        var call = callId.Trim();
        if (await d.ListAsync<AiCallEvent>(Events, call, ct) is { Count: > 0 }) return null;
        var ev = build($"ae-{await d.NextAsync("ae", ct)}");
        return await d.InsertAsync(Events, ev.Id, ev, call, ct) ? ev : null;
    }
    public async Task<AiCallEvent?> GetEventAsync(string callId, CancellationToken ct = default) => (await d.ListAsync<AiCallEvent>(Events, callId.Trim(), ct)).FirstOrDefault();
    public Task<IReadOnlyList<AiCallEvent>> EventsAsync(CancellationToken ct = default) => d.ListAsync<AiCallEvent>(Events, null, ct);
}

public sealed class PgContactTouchStore(IDocs d) : IContactTouchStore
{
    private const string T = "psi_contact_touches";
    public Task<int> AddRangeAsync(IReadOnlyList<ContactTouch> touches, CancellationToken ct = default)
        => d.InsertManyIfNewAsync(T, touches.Select(t => (t.Key, "", t)).ToList(), ct);
    public Task<IReadOnlyList<ContactTouch>> ListAsync(CancellationToken ct = default) => d.ListAsync<ContactTouch>(T, null, ct);
}

public sealed class PgMsChecklistStore(IDocs d) : IMsChecklistStore
{
    private const string T = "psi_ms_checklists";
    public Task<MsChecklist?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<MsChecklist>(T, id, ct);
    public Task<IReadOnlyList<MsChecklist>> ListAsync(CancellationToken ct = default) => d.ListAsync<MsChecklist>(T, null, ct);
    public Task AddAsync(MsChecklist c, CancellationToken ct = default) => d.UpsertAsync(T, [(c.Id, "", c)], ct);
    public Task UpdateAsync(IReadOnlyList<MsChecklist> changed, CancellationToken ct = default) => d.UpsertAsync(T, changed.Select(c => (c.Id, "", c)).ToList(), ct);
    public Task RemoveAsync(string id, CancellationToken ct = default) => d.DeleteAsync(T, id, ct);
}

public sealed class PgMsScenarioStore(IDocs d) : IMsScenarioStore
{
    private const string T = "psi_ms_scenarios";
    public Task<MsScenario?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<MsScenario>(T, id, ct);
    public Task<IReadOnlyList<MsScenario>> ListAsync(CancellationToken ct = default) => d.ListAsync<MsScenario>(T, null, ct);
    public Task AddAsync(MsScenario s, CancellationToken ct = default) => d.UpsertAsync(T, [(s.Id, "", s)], ct);
    public Task UpdateAsync(MsScenario s, CancellationToken ct = default) => d.UpsertAsync(T, [(s.Id, "", s)], ct);
}

public sealed class PgMsAssignmentStore(IDocs d) : IMsAssignmentStore
{
    private const string T = "psi_ms_assignments", A = "psi_ms_answers";
    public Task<MsAssignment?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<MsAssignment>(T, id, ct);
    public Task<MsAssignment?> GetByTokenHashAsync(string hash, CancellationToken ct = default) => d.FindAsync<MsAssignment>(T, "tokenHash", hash, ct);
    public Task<IReadOnlyList<MsAssignment>> ListAsync(CancellationToken ct = default) => d.ListAsync<MsAssignment>(T, null, ct);
    public Task AddAsync(MsAssignment a, CancellationToken ct = default) => d.UpsertAsync(T, [(a.Id, "", a)], ct);
    public Task UpdateAsync(MsAssignment a, CancellationToken ct = default) => d.UpsertAsync(T, [(a.Id, "", a)], ct);
    public Task<IReadOnlyList<MsAnswer>> AnswersAsync(string assignmentId, CancellationToken ct = default) => d.ListAsync<MsAnswer>(A, assignmentId, ct);
    public Task ReplaceAnswersAsync(string assignmentId, IReadOnlyList<MsAnswer> answers, CancellationToken ct = default)
        => d.ReplaceGroupAsync(A, assignmentId, answers.Select(x => ($"{assignmentId}|{x.QuestionId}", x)).ToList(), ct);
}

public sealed class PgHrStore(IDocs d) : IHrStore
{
    private Task Put<T>(string table, IEnumerable<T> items, Func<T, string> id, Func<T, string>? group = null)
        => d.UpsertAsync(table, items.Select(i => (id(i), group?.Invoke(i) ?? "", i)).ToList());

    public Task UpsertDepartmentsAsync(IEnumerable<HrDepartment> items, CancellationToken ct = default) => Put("psi_hr_departments", items, x => x.Id.ToString());
    public Task<IReadOnlyList<HrDepartment>> DepartmentsAsync(CancellationToken ct = default) => d.ListAsync<HrDepartment>("psi_hr_departments", null, ct);
    public Task UpsertJobsAsync(IEnumerable<HrJob> items, CancellationToken ct = default) => Put("psi_hr_jobs", items, x => x.Id.ToString());
    public Task<IReadOnlyList<HrJob>> JobsAsync(CancellationToken ct = default) => d.ListAsync<HrJob>("psi_hr_jobs", null, ct);
    public Task UpsertEmployeesAsync(IEnumerable<HrEmployee> items, CancellationToken ct = default) => Put("psi_hr_employees", items, x => x.Ref);
    public Task<IReadOnlyList<HrEmployee>> EmployeesAsync(CancellationToken ct = default) => d.ListAsync<HrEmployee>("psi_hr_employees", null, ct);
    public Task AddEnvMovesAsync(IEnumerable<HrEnvMove> items, CancellationToken ct = default)
        => d.InsertManyIfNewAsync("psi_hr_env_moves", items.Select(m => (PgText.Hash(m), "", m)).ToList(), ct);
    public Task<IReadOnlyList<HrEnvMove>> EnvMovesAsync(CancellationToken ct = default) => d.ListAsync<HrEnvMove>("psi_hr_env_moves", null, ct);
    public Task UpsertKpisAsync(IEnumerable<HrKpi> items, CancellationToken ct = default) => Put("psi_hr_kpis", items, x => x.Id.ToString());
    public Task<IReadOnlyList<HrKpi>> KpisAsync(CancellationToken ct = default) => d.ListAsync<HrKpi>("psi_hr_kpis", null, ct);
    public Task UpsertScoresAsync(IEnumerable<HrKpiScore> items, CancellationToken ct = default) => Put("psi_hr_kpi_scores", items, x => $"{x.EmployeeRef}|{x.KpiId}|{x.Period}");
    public Task<IReadOnlyList<HrKpiScore>> ScoresAsync(CancellationToken ct = default) => d.ListAsync<HrKpiScore>("psi_hr_kpi_scores", null, ct);
    public Task UpsertSkillTargetsAsync(IEnumerable<HrSkillTarget> items, CancellationToken ct = default) => Put("psi_hr_skill_targets", items, x => $"{x.JobId}|{x.SkillId}");
    public Task<IReadOnlyList<HrSkillTarget>> SkillTargetsAsync(CancellationToken ct = default) => d.ListAsync<HrSkillTarget>("psi_hr_skill_targets", null, ct);
    public Task UpsertEmployeeSkillsAsync(IEnumerable<HrEmployeeSkill> items, CancellationToken ct = default) => Put("psi_hr_employee_skills", items, x => $"{x.EmployeeRef}|{x.SkillId}");
    public Task<IReadOnlyList<HrEmployeeSkill>> EmployeeSkillsAsync(CancellationToken ct = default) => d.ListAsync<HrEmployeeSkill>("psi_hr_employee_skills", null, ct);
    public Task UpsertEventsAsync(IEnumerable<HrEvent> items, CancellationToken ct = default) => Put("psi_hr_events", items, x => $"{x.RecordId}|{x.Area}|{x.EventId}");
    public Task<IReadOnlyList<HrEvent>> EventsAsync(CancellationToken ct = default) => d.ListAsync<HrEvent>("psi_hr_events", null, ct);
    public Task<IReadOnlyList<HrSlaRule>> RulesAsync(CancellationToken ct = default) => d.ListAsync<HrSlaRule>("psi_hr_sla_rules", null, ct);
    public Task<HrSlaRule?> GetRuleAsync(string id, CancellationToken ct = default) => d.GetAsync<HrSlaRule>("psi_hr_sla_rules", id, ct);
    public Task SaveRuleAsync(HrSlaRule rule, CancellationToken ct = default) => d.UpsertAsync("psi_hr_sla_rules", [(rule.Id, "", rule)], ct);
    public Task ReplaceResultsAsync(string ruleId, IEnumerable<HrSlaResult> items, CancellationToken ct = default)
        => d.ReplaceGroupAsync("psi_hr_sla_results", ruleId, items.Select((x, i) => ($"{ruleId}|{i}", x)).ToList(), ct);
    public Task<IReadOnlyList<HrSlaResult>> ResultsAsync(CancellationToken ct = default) => d.ListAsync<HrSlaResult>("psi_hr_sla_results", null, ct);
    public Task UpsertCyclesAsync(IEnumerable<HrAppraisalCycle> items, CancellationToken ct = default) => Put("psi_hr_cycles", items, x => x.Id);
    public Task<IReadOnlyList<HrAppraisalCycle>> CyclesAsync(CancellationToken ct = default) => d.ListAsync<HrAppraisalCycle>("psi_hr_cycles", null, ct);
    public Task UpsertAppraisalsAsync(IEnumerable<HrAppraisal> items, CancellationToken ct = default) => Put("psi_hr_appraisals", items, x => $"{x.EmployeeRef}|{x.CycleId}");
    public Task<IReadOnlyList<HrAppraisal>> AppraisalsAsync(CancellationToken ct = default) => d.ListAsync<HrAppraisal>("psi_hr_appraisals", null, ct);
    public Task UpsertCasesAsync(IEnumerable<HrLifecycleCase> items, CancellationToken ct = default) => Put("psi_hr_cases", items, x => x.Id);
    public Task<IReadOnlyList<HrLifecycleCase>> CasesAsync(CancellationToken ct = default) => d.ListAsync<HrLifecycleCase>("psi_hr_cases", null, ct);
    public Task UpsertStepsAsync(IEnumerable<HrLifecycleStep> items, CancellationToken ct = default) => Put("psi_hr_steps", items, x => $"{x.CaseId}|{x.StepId}");
    public Task<IReadOnlyList<HrLifecycleStep>> StepsAsync(CancellationToken ct = default) => d.ListAsync<HrLifecycleStep>("psi_hr_steps", null, ct);
    public Task ReplacePersonasAsync(IEnumerable<HrPersonaRow> items, CancellationToken ct = default)
        => d.ReplaceGroupAsync("psi_hr_personas", "all", items.Select((x, i) => ($"p|{i}", x)).ToList(), ct);
    public Task<IReadOnlyList<HrPersonaRow>> PersonasAsync(CancellationToken ct = default) => d.ListAsync<HrPersonaRow>("psi_hr_personas", null, ct);
    public Task RecordSyncAsync(string model, string label, int count, DateTimeOffset at, CancellationToken ct = default)
        => d.UpsertAsync("psi_hr_sync_log", [(model, "", new HrSyncEntry(model, label, count, at))], ct);
    public Task<IReadOnlyList<HrSyncEntry>> SyncLogAsync(CancellationToken ct = default) => d.ListAsync<HrSyncEntry>("psi_hr_sync_log", null, ct);
}

public sealed class PgCollectionStore(IDocs d) : ICollectionStore
{
    private const string T = "psi_collections";
    public Task<IReadOnlyList<CollectionDoc>> AllAsync(CancellationToken ct = default) => d.ListAsync<CollectionDoc>(T, null, ct);
    public Task<CollectionDoc?> GetAsync(string name, CancellationToken ct = default) => d.GetAsync<CollectionDoc>(T, name, ct);
    public Task<bool> TrySaveAsync(CollectionDoc next, long expectedVersion, CancellationToken ct = default) =>
        expectedVersion == 0
            ? d.InsertAsync(T, next.Name, next, "", ct)
            : d.ReplaceIfAsync(T, next.Name, next, "version", expectedVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
}

/// <summary>PropX (29 Nov): events, requests, other records, surveys, suppressions and the send log, each in its own table.</summary>
public sealed class PgPropxStore(IDocs d) : IPropxStore
{
    private const string E = "psi_propx_events", Rq = "psi_propx_requests", Rc = "psi_propx_records", S = "psi_propx_surveys", Su = "psi_propx_suppressions", L = "psi_propx_sendlog";
    public Task<bool> AddEventAsync(PropxEvent e, CancellationToken ct = default) => d.InsertAsync(E, e.EventId, e, e.EventType, ct);
    public Task UpdateEventAsync(PropxEvent e, CancellationToken ct = default) => d.UpsertAsync(E, [(e.EventId, e.EventType, e)], ct);
    public Task<IReadOnlyList<PropxEvent>> EventsAsync(CancellationToken ct = default) => d.ListAsync<PropxEvent>(E, null, ct);
    public Task<PropxRequest?> GetRequestAsync(string reference, CancellationToken ct = default) => d.GetAsync<PropxRequest>(Rq, reference, ct);
    public Task UpsertRequestAsync(PropxRequest r, CancellationToken ct = default) => d.UpsertAsync(Rq, [(r.Ref, "", r)], ct);
    public Task<IReadOnlyList<PropxRequest>> RequestsAsync(CancellationToken ct = default) => d.ListAsync<PropxRequest>(Rq, null, ct);
    public Task UpsertRecordAsync(PropxRecord r, CancellationToken ct = default) => d.UpsertAsync(Rc, [($"{r.Kind}|{r.Id}", r.Kind, r)], ct);
    public Task<IReadOnlyList<PropxRecord>> RecordsAsync(string kind, CancellationToken ct = default) => d.ListAsync<PropxRecord>(Rc, kind, ct);
    public Task AddSurveyAsync(PropxSurvey s, CancellationToken ct = default) => d.InsertAsync(S, s.Id, s, s.ContactId, ct);
    public Task UpdateSurveyAsync(PropxSurvey s, CancellationToken ct = default) => d.UpsertAsync(S, [(s.Id, s.ContactId, s)], ct);
    public Task<IReadOnlyList<PropxSurvey>> SurveysAsync(CancellationToken ct = default) => d.ListAsync<PropxSurvey>(S, null, ct);
    public Task UpsertSuppressionAsync(PropxSuppression s, CancellationToken ct = default) => d.UpsertAsync(Su, [($"{s.ContactId}|{s.Reason}|{s.CaseRef}|{s.From:O}", s.ContactId, s)], ct);
    public Task<IReadOnlyList<PropxSuppression>> SuppressionsAsync(CancellationToken ct = default) => d.ListAsync<PropxSuppression>(Su, null, ct);
    public Task AppendLogAsync(PropxSendLog l, CancellationToken ct = default) => d.InsertAsync(L, l.Id, l, l.ContactId, ct);
    public Task<IReadOnlyList<PropxSendLog>> LogAsync(CancellationToken ct = default) => d.ListAsync<PropxSendLog>(L, null, ct);
}

/// <summary>29 Nov: mystery shopper cases (also used in memory over InMemoryDocs). Each save checks the case's rev.</summary>
public sealed class PgShopperCaseStore(IDocs d) : IShopperCaseStore
{
    private const string T = "psi_shopper_cases";
    public Task<IReadOnlyList<ShopperCase>> ListAsync(CancellationToken ct = default) => d.ListAsync<ShopperCase>(T, null, ct);
    public Task<ShopperCase?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<ShopperCase>(T, id, ct);
    public Task<bool> TryReplaceAsync(ShopperCase next, int expectedRev, CancellationToken ct = default)
        => d.ReplaceIfAsync(T, next.Id, next, "rev", expectedRev.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
    public Task<int> ImportAsync(IReadOnlyList<ShopperCase> items, CancellationToken ct = default)
        => items.Count == 0 ? Task.FromResult(0) : d.InsertManyIfNewAsync(T, items.Select(i => (i.Id, i.EnvId.ToString().ToLowerInvariant(), i)).ToList(), ct);
}

/// <summary>29 Nov: survey invitations per person (group = contact id), the send log (group = day) and in-app answer ids. Also used in memory.</summary>
public sealed class PgSurveyContactStore(IDocs d) : ISurveyContactStore
{
    private const string Inv = "psi_survey_invitations";
    private const string Log = "psi_survey_send_log";
    private const string App = "psi_survey_app_answers";
    public Task<IReadOnlyList<PsiCx.Rules.SurveyInvitation>> InvitationsAsync(string contactId, CancellationToken ct = default) => d.ListAsync<PsiCx.Rules.SurveyInvitation>(Inv, contactId, ct);
    public Task AddInvitationAsync(PsiCx.Rules.SurveyInvitation i, CancellationToken ct = default) => d.InsertAsync(Inv, i.Id, i, i.ContactId, ct);
    public Task AddLogAsync(SurveySendLogLine line, CancellationToken ct = default) => d.InsertAsync(Log, line.Id, line, line.At.ToString("yyyy-MM-dd"), ct);
    public Task<IReadOnlyList<SurveySendLogLine>> LogAsync(CancellationToken ct = default) => d.ListAsync<SurveySendLogLine>(Log, null, ct);
    public Task<bool> TryAddAppAnswerAsync(string answerId, JsonElement raw, CancellationToken ct = default) => d.InsertAsync(App, answerId, raw, "", ct);
}

/// <summary>29 Nov: employee surveys, their frozen recipients (group = survey) and answers (group = survey; the id survey|key makes one answer per employee).</summary>
public sealed class PgHrSurveyStore(IDocs d) : IHrSurveyStore
{
    private const string S = "psi_hr_surveys";
    private const string R = "psi_hr_survey_recipients";
    private const string A = "psi_hr_survey_responses";
    public Task<IReadOnlyList<HrSurvey>> ListAsync(CancellationToken ct = default) => d.ListAsync<HrSurvey>(S, null, ct);
    public Task<HrSurvey?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<HrSurvey>(S, id, ct);
    public Task SaveAsync(HrSurvey s, CancellationToken ct = default) => d.UpsertAsync(S, [(s.Id, "", s)], ct);
    public Task<IReadOnlyList<HrSurveyRecipient>> RecipientsAsync(string surveyId, CancellationToken ct = default) => d.ListAsync<HrSurveyRecipient>(R, surveyId, ct);
    public Task<IReadOnlyList<HrSurveyRecipient>> AllRecipientsAsync(CancellationToken ct = default) => d.ListAsync<HrSurveyRecipient>(R, null, ct);
    public Task<HrSurveyRecipient?> RecipientByTokenHashAsync(string hash, CancellationToken ct = default) => d.FindAsync<HrSurveyRecipient>(R, "tokenHash", hash, ct);
    public Task SaveRecipientsAsync(IReadOnlyList<HrSurveyRecipient> items, CancellationToken ct = default) =>
        items.Count == 0 ? Task.CompletedTask : d.UpsertAsync(R, items.Select(r => (r.Id, r.SurveyId, r)).ToList(), ct);
    public Task<bool> TryAddResponseAsync(HrSurveyResponse r, CancellationToken ct = default) => d.InsertAsync(A, r.Id, r, r.SurveyId, ct);
    public Task<IReadOnlyList<HrSurveyResponse>> ResponsesAsync(string surveyId, CancellationToken ct = default) => d.ListAsync<HrSurveyResponse>(A, surveyId, ct);
}

/// <summary>29 Nov: in-app notifications (group = the person; the id is a hash of person and key, so each is made once).</summary>
public sealed class PgNotificationStore(IDocs d) : INotificationStore
{
    private const string T = "psi_notifications";
    public Task<bool> TryAddAsync(Notification n, CancellationToken ct = default) => d.InsertAsync(T, n.Id, n, n.UserId, ct);
    public Task<IReadOnlyList<Notification>> MineAsync(string userId, CancellationToken ct = default) => d.ListAsync<Notification>(T, userId, ct);
    public Task SaveAsync(IReadOnlyList<Notification> items, CancellationToken ct = default) =>
        items.Count == 0 ? Task.CompletedTask : d.UpsertAsync(T, items.Select(n => (n.Id, n.UserId, n)).ToList(), ct);
}

/// <summary>29 Nov: the weekly sample (group = ISO week) and the supervisor tests (one document per test).</summary>
public sealed class PgWeeklySampleStore(IDocs d) : IWeeklySampleStore
{
    private const string S = "psi_weekly_sample";
    private const string T = "psi_supervisor_tests";
    public Task<IReadOnlyList<WeeklySampleRow>> WeekAsync(string week, CancellationToken ct = default) => d.ListAsync<WeeklySampleRow>(S, week, ct);
    public Task<WeeklySampleRow?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<WeeklySampleRow>(S, id, ct);
    public Task SaveAsync(IReadOnlyList<WeeklySampleRow> rows, CancellationToken ct = default) =>
        rows.Count == 0 ? Task.CompletedTask : d.UpsertAsync(S, rows.Select(r => (r.Id, r.Week, r)).ToList(), ct);
    public Task<IReadOnlyList<PsiCx.Rules.SupervisorTest>> TestsAsync(CancellationToken ct = default) => d.ListAsync<PsiCx.Rules.SupervisorTest>(T, null, ct);
    public Task ReplaceTestsAsync(IReadOnlyList<PsiCx.Rules.SupervisorTest> tests, CancellationToken ct = default) =>
        d.ReplaceGroupAsync(T, "", tests.Select(t => (t.Id, t)).ToList(), ct);
}

/// <summary>29 Nov: the close-the-loop call list (group = environment). Each save checks the row's rev.</summary>
public sealed class PgCloseLoopStore(IDocs d) : ICloseLoopStore
{
    private const string T = "psi_close_loop";
    public Task<IReadOnlyList<CloseLoopItem>> ListAsync(CancellationToken ct = default) => d.ListAsync<CloseLoopItem>(T, null, ct);
    public Task<CloseLoopItem?> GetAsync(string id, CancellationToken ct = default) => d.GetAsync<CloseLoopItem>(T, id, ct);
    public Task<bool> TryReplaceAsync(CloseLoopItem next, int expectedRev, CancellationToken ct = default) =>
        d.ReplaceIfAsync(T, next.Id, next, "rev", expectedRev.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
    public Task<int> ImportAsync(IReadOnlyList<CloseLoopItem> items, CancellationToken ct = default) =>
        items.Count == 0 ? Task.FromResult(0) : d.InsertManyIfNewAsync(T, items.Select(i => (i.Id, i.EnvId.ToString().ToLowerInvariant(), i)).ToList(), ct);
}

/// <summary>30 Nov: the events product apps send (PSI Wallet first); id = product|event id (a replay is refused), group = the product.</summary>
public sealed class PgProductEventStore(IDocs d) : IProductEventStore
{
    private const string T = "psi_product_events";
    public Task<bool> TryAddAsync(StoredProductEvent e, CancellationToken ct = default) => d.InsertAsync(T, $"{e.Product}|{e.Event.EventId}", e, e.Product, ct);
    public Task<IReadOnlyList<StoredProductEvent>> ListAsync(string product, CancellationToken ct = default) => d.ListAsync<StoredProductEvent>(T, product, ct);
    public Task SaveAsync(StoredProductEvent e, CancellationToken ct = default) => d.UpsertAsync(T, [($"{e.Product}|{e.Event.EventId}", e.Product, e)], ct);
}
