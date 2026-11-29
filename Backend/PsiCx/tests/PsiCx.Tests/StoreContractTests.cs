using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>
/// The same checks run on the in-memory store and on the database store (over <see cref="MemoryDocs"/>).
/// If both pass, the services behave the same on either, so switching storage never changes a rule.
/// </summary>
public class StoreContractTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 29, 8, 0, 0, TimeSpan.FromHours(4));
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();

    // ---- settings: versions must follow one by one ----
    private static async Task SettingsCheck(ISettingsStore s)
    {
        SettingVersion V(int n) => new("rules", n, J($"{{\"n\":{n}}}"), T0.AddMinutes(n), "u1", Cxmgr, n == 1 ? "first" : null);
        Assert.Null(await s.CurrentAsync("rules"));
        Assert.False(await s.TryAppendAsync(V(2)));            // cannot skip version 1
        Assert.True(await s.TryAppendAsync(V(1)));
        Assert.False(await s.TryAppendAsync(V(1)));            // cannot write version 1 twice
        Assert.True(await s.TryAppendAsync(V(2)));
        Assert.Equal(2, (await s.CurrentAsync("rules"))!.Version);
        Assert.Equal(new[] { 1, 2 }, (await s.HistoryAsync("rules")).Select(x => x.Version).ToArray());
        Assert.Equal("first", (await s.HistoryAsync("rules"))[0].Note);
        Assert.Equal(2, (await s.CurrentAsync("rules"))!.Value.GetProperty("n").GetInt32());
        Assert.Empty(await s.HistoryAsync("other"));
    }
    [Fact] public Task Settings_in_memory() => SettingsCheck(new InMemorySettingsStore());
    [Fact] public Task Settings_in_database() => SettingsCheck(new PgSettingsStore(new MemoryDocs()));

    // ---- audit: newest first, filters, paging ----
    private static async Task AuditCheck(IAuditStore s)
    {
        AuditEntry E(string id, string user, AuditKind k, int min) => new(id, T0.AddMinutes(min), user, $"{user}@psi.sample", Cxteam, k, new Bi("d", "د"), "/home");
        await s.AppendAsync(E("a1", "u1", AuditKind.SignIn, 0));
        await s.AppendAsync(E("a2", "u2", AuditKind.PageOpened, 1));
        await s.AppendAsync(E("a3", "u1", AuditKind.PageOpened, 2));
        Assert.Equal("a3", (await s.LastByUserAsync("u1"))!.Id);
        Assert.Null(await s.LastByUserAsync("nobody"));
        var all = await s.QueryAsync(new AuditQuery());
        Assert.Equal(3, all.Total);
        Assert.Equal(new[] { "a3", "a2", "a1" }, all.Items.Select(x => x.Id).ToArray());
        Assert.Equal(2, (await s.QueryAsync(new AuditQuery(UserId: "u1"))).Total);
        Assert.Equal(2, (await s.QueryAsync(new AuditQuery(Kind: AuditKind.PageOpened))).Total);
        Assert.Equal(1, (await s.QueryAsync(new AuditQuery(From: T0.AddMinutes(1), To: T0.AddMinutes(1)))).Total);
        var page = await s.QueryAsync(new AuditQuery(Skip: 1, Take: 1));
        Assert.Equal(3, page.Total);
        Assert.Equal("a2", page.Items.Single().Id);
        Assert.Equal(AuditKind.PageOpened, page.Items.Single().Kind);
        Assert.Equal("د", page.Items.Single().Detail.Ar);
    }
    [Fact] public Task Audit_in_memory() => AuditCheck(new InMemoryAuditStore());
    [Fact] public Task Audit_in_database() => AuditCheck(new PgAuditStore(new MemoryDocs()));

    // ---- users and custom roles ----
    private static PortalUser U(string id, string email, string? hash = null) =>
        new(id, email, "Name " + id, Cxteam, "cr-1", EnvId.Auh, UserStatus.Invited, T0, null, hash, "u-boss", true, MsAccess: false);

    private static async Task UsersCheck(IUserStore s, ICustomRoleStore roles)
    {
        Assert.True(await s.AddAsync(U("u1", "a@psi.sample", "h1")));
        Assert.False(await s.AddAsync(U("u2", "a@psi.sample")));                 // same email
        Assert.True(await s.AddAsync(U("u3", "b@psi.sample")));
        Assert.Equal("u1", (await s.GetByEmailAsync("  A@PSI.sample "))!.Id);     // spaces and case do not matter
        Assert.Equal("u1", (await s.GetByTokenHashAsync("h1"))!.Id);
        Assert.Null(await s.GetByTokenHashAsync("nope"));
        await s.UpdateAsync(U("u1", "a@psi.sample") with { Status = UserStatus.Active, InviteTokenHash = null });
        Assert.Null(await s.GetByTokenHashAsync("h1"));
        var got = (await s.GetAsync("u1"))!;
        Assert.Equal(UserStatus.Active, got.Status); Assert.Equal<bool?>(false, got.MsAccess); Assert.Equal(EnvId.Auh, got.EnvId);
        Assert.Equal(new[] { "u1", "u3" }, (await s.ListAsync()).Select(x => x.Id).ToArray());   // order kept after update
        await s.RemoveAsync("u3");
        Assert.Single(await s.ListAsync());

        await roles.UpsertAsync(new CustomRole("cr-1", "Viewer", new Dictionary<string, ScreenAccess> { ["/home"] = ScreenAccess.View }));
        await roles.UpsertAsync(new CustomRole("cr-1", "Viewer 2", new Dictionary<string, ScreenAccess> { ["/home"] = ScreenAccess.Edit }));
        var r = (await roles.GetAsync("cr-1"))!;
        Assert.Equal("Viewer 2", r.Name); Assert.Equal(ScreenAccess.Edit, r.Screens["/home"]);
        Assert.Single(await roles.ListAsync());
        await roles.RemoveAsync("cr-1");
        Assert.Null(await roles.GetAsync("cr-1"));
    }
    [Fact] public Task Users_in_memory() => UsersCheck(new InMemoryUserStore(), new InMemoryCustomRoleStore());
    [Fact] public Task Users_in_database() { var d = new MemoryDocs(); return UsersCheck(new PgUserStore(d), new PgCustomRoleStore(d)); }

    // ---- signals: the same event is never counted twice ----
    private static async Task SignalsCheck(ISignalStore s)
    {
        var sig = new Signal("sg-1", SignalKind.Complaint, ProductId.Re, "Abu Dhabi", EnvId.Auh, "Delay", T0);
        Assert.True(await s.AddAsync(sig));
        Assert.False(await s.AddAsync(sig));
        var back = (await s.ListAsync()).Single();
        Assert.Equal(SignalKind.Complaint, back.Kind); Assert.Equal(T0, back.OccurredAt); Assert.Null(back.PersonId);
    }
    [Fact] public Task Signals_in_memory() => SignalsCheck(new InMemorySignalStore());
    [Fact] public Task Signals_in_database() => SignalsCheck(new PgSignalStore(new MemoryDocs()));

    // ---- fixes: ids are never reused, a replace needs the status the caller read ----
    private static CorrectiveAction Fix(string id, FixStatus st) => new()
    {
        Id = id, Kind = FixKind.Process, Title = new Bi("Fix it", "أصلحه"), Owner = "Head of Sales Support", Product = ProductId.Re,
        Status = st, ProposedAt = T0, DueAt = T0.AddDays(7), VerificationDueAt = T0.AddDays(60),
        AuditLog = [new FixAuditLine(T0, "cxmgr", new Bi("Proposed", "مقترح"))],
    };

    private static async Task FixesCheck(IFixStore s, IInvestigationStore inv)
    {
        var a = await s.AddAsync(id => Fix(id, FixStatus.Proposed));
        var b = await s.AddAsync(id => Fix(id, FixStatus.Proposed));
        Assert.Equal("ca-1", a.Id); Assert.Equal("ca-2", b.Id);
        Assert.False(await s.TryReplaceAsync(Fix("ca-1", FixStatus.Approved), FixStatus.Approved));   // it is still Proposed
        Assert.True(await s.TryReplaceAsync(Fix("ca-1", FixStatus.Approved), FixStatus.Proposed));
        Assert.False(await s.TryReplaceAsync(Fix("ca-1", FixStatus.InProgress), FixStatus.Proposed)); // second click
        Assert.False(await s.TryReplaceAsync(Fix("ca-9", FixStatus.Approved), FixStatus.Proposed));
        var got = (await s.GetAsync("ca-1"))!;
        Assert.Equal(FixStatus.Approved, got.Status); Assert.Equal("أصلحه", got.Title.Ar); Assert.Single(got.AuditLog);
        Assert.Equal(new[] { "ca-1", "ca-2" }, (await s.ListAsync()).Select(x => x.Id).ToArray());
        Assert.Null(await s.GetAsync("nope"));

        var i1 = await inv.AddAsync(id => new Investigation { Id = id, PatternId = "pt-1", Kind = InvestigationKind.DataReview, Status = InvestigationStatus.Requested });
        Assert.Equal("inv-1", i1.Id);
        Assert.Equal(InvestigationKind.DataReview, (await inv.ListAsync()).Single().Kind);
    }
    [Fact] public Task Fixes_in_memory() => FixesCheck(new InMemoryFixStore(), new InMemoryInvestigationStore());
    [Fact] public Task Fixes_in_database() { var d = new MemoryDocs(); return FixesCheck(new PgFixStore(d), new PgInvestigationStore(d)); }

    // ---- AI call centre ----
    private static async Task AiCheck(IAiCallStore s)
    {
        var day1 = new DateOnly(2026, 11, 20); var day2 = new DateOnly(2026, 11, 21); var day3 = new DateOnly(2026, 11, 22);
        AiCallDailyRow R(DateOnly d, int n) => new(d, EnvId.Auh, "Launch", "Answered", n, n, 1.5m);
        AiCallDailyExtra X(DateOnly d) => new(d, EnvId.Auh, "Launch", new DropBuckets(1, 2, 3), new SentimentSplit(4, 5, 6));
        await s.ReplaceDailyAsync(day1, day3, [R(day1, 1), R(day2, 2), R(day3, 3)], [X(day1), X(day2)], T0);
        await s.ReplaceDailyAsync(day2, day3, [R(day2, 20)], [], T0.AddHours(1));        // days 2 and 3 are replaced, day 1 stays
        var rows = await s.RowsAsync();
        Assert.Equal(new[] { 1, 20 }, rows.Select(r => r.Contacts).ToArray());
        Assert.Equal(1.5m, rows[0].Cost);
        var ex = await s.ExtrasAsync();
        Assert.Single(ex); Assert.Equal(2, ex[0].Drops.After1min); Assert.Equal(6, ex[0].Sentiment.Negative);
        Assert.Equal(T0.AddHours(1), await s.LastRefreshAsync());

        await s.UpsertCampaignsAsync([new("Launch", EnvId.Auh, 100, 50, day1)], T0.AddHours(2));
        await s.UpsertCampaignsAsync([new("Launch", EnvId.Auh, 120, 60, day1)], T0.AddHours(3));
        Assert.Equal(120, (await s.CampaignsAsync()).Single().Targeted);
        Assert.Equal(T0.AddHours(3), await s.LastRefreshAsync());

        AiCallEvent Ev(string id) => new(id, "call-9", T0, EnvId.Auh, "Launch", "ANSWERED", MappedResult.Successful, CallDirection.Outbound, CallHandler.Ai, 90, CallSentiment.Positive, null, null, true, false, null);
        var e1 = await s.AddEventAsync(" call-9 ", Ev);
        Assert.Equal("ae-1", e1!.Id);
        Assert.Null(await s.AddEventAsync("call-9", Ev));                                 // the same call is never added twice
        Assert.Equal("ae-1", (await s.GetEventAsync("call-9"))!.Id);
        Assert.Equal(MappedResult.Successful, (await s.EventsAsync()).Single().Result);
    }
    [Fact] public Task AiCalls_in_memory() => AiCheck(new InMemoryAiCallStore());
    [Fact] public Task AiCalls_in_database() => AiCheck(new PgAiCallStore(new MemoryDocs()));

    // ---- contact touches: the same key is counted once ----
    private static async Task TouchCheck(IContactTouchStore s)
    {
        ContactTouch C(string key) => new("crm-1", EnvId.Auh, T0, "Launch", TouchChannel.AiCall, "answered", 40, key);
        Assert.Equal(2, await s.AddRangeAsync([C("k1"), C("k2")]));
        Assert.Equal(1, await s.AddRangeAsync([C("k2"), C("k3")]));
        Assert.Equal(3, (await s.ListAsync()).Count);
    }
    [Fact] public Task Touches_in_memory() => TouchCheck(new InMemoryContactTouchStore());
    [Fact] public Task Touches_in_database() => TouchCheck(new PgContactTouchStore(new MemoryDocs()));

    // ---- mystery shopper answers are replaced as a set ----
    private static async Task MsAnswersCheck(IMsAssignmentStore s)
    {
        MsAnswer A(string a, string q, string v) => new(a, q, J($"\"{v}\""), T0);
        await s.ReplaceAnswersAsync("as-1", [A("as-1", "q1", "x"), A("as-1", "q2", "y")]);
        await s.ReplaceAnswersAsync("as-2", [A("as-2", "q1", "z")]);
        await s.ReplaceAnswersAsync("as-1", [A("as-1", "q1", "new")]);
        var one = await s.AnswersAsync("as-1");
        Assert.Single(one); Assert.Equal("new", one[0].Value.GetString());
        Assert.Single(await s.AnswersAsync("as-2"));
        Assert.Empty(await s.AnswersAsync("as-3"));
    }
    [Fact] public Task MsAnswers_in_memory() => MsAnswersCheck(new InMemoryMsAssignmentStore());
    [Fact] public Task MsAnswers_in_database() => MsAnswersCheck(new PgMsAssignmentStore(new MemoryDocs()));

    // ---- HR: upserts, replaced sets, the sync log ----
    private static async Task HrCheck(IHrStore s)
    {
        await s.UpsertDepartmentsAsync([new(1, EnvId.Auh, "Sales", "المبيعات", null, true), new(2, EnvId.Auh, "HR", "الموارد", null, false)]);
        await s.UpsertDepartmentsAsync([new(1, EnvId.Auh, "Sales team", "المبيعات", null, true)]);
        var deps = await s.DepartmentsAsync();
        Assert.Equal(2, deps.Count); Assert.Equal("Sales team", deps[0].NameEn);

        await s.ReplacePersonasAsync([new("E1", "star", 90, 95, 1, T0), new("E2", "steady", 80, 80, 0, T0)]);
        await s.ReplacePersonasAsync([new("E3", "star", 91, 95, 1, T0)]);
        Assert.Equal("E3", (await s.PersonasAsync()).Single().EmployeeRef);

        HrSlaResult R(string rule, string rec) => new(rule, 1, rec, EnvId.Auh, SlaArea.Recruitment, null, SlaStatus.Met, 2m, T0, T0);
        await s.ReplaceResultsAsync("r1", [R("r1", "a"), R("r1", "b")]);
        await s.ReplaceResultsAsync("r2", [R("r2", "c")]);
        await s.ReplaceResultsAsync("r1", [R("r1", "z")]);
        Assert.Equal(new[] { "c", "z" }.OrderBy(x => x), (await s.ResultsAsync()).Select(x => x.RecordId).OrderBy(x => x));

        await s.RecordSyncAsync("hr.employee", "Employees", 10, T0);
        await s.RecordSyncAsync("hr.employee", "Employees", 12, T0.AddHours(1));
        var log = await s.SyncLogAsync();
        Assert.Single(log); Assert.Equal(12, log[0].Count);

        var mv = new HrEnvMove("E1", EnvId.Dub, EnvId.Auh, new DateOnly(2026, 1, 1));
        await s.AddEnvMovesAsync([mv]); await s.AddEnvMovesAsync([mv]);
        Assert.Single(await s.EnvMovesAsync());
    }
    [Fact] public Task Hr_in_memory() => HrCheck(new InMemoryHrStore());
    [Fact] public Task Hr_in_database() => HrCheck(new PgHrStore(new MemoryDocs()));

    // ---- the tables the code writes to must exist in the schema ----
    [Fact]
    public void Every_table_the_stores_use_is_in_the_schema()
    {
        var known = PgSchema.Tables.Select(t => t.Table).ToHashSet();
        var src = Directory.GetFiles(FindRoot("src/PsiCx.Infrastructure/Postgres"), "PgStores.cs").Single();
        var used = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(src), "\"(psi_[a-z_]+)\"").Select(m => m.Groups[1].Value).Distinct();
        foreach (var t in used) Assert.True(known.Contains(t), $"{t} is used by a store but is not in PgSchema");
        Assert.Equal(PgSchema.Tables.Length, known.Count);   // no table listed twice
    }

    [Fact]
    public void The_schema_script_is_safe_to_repeat_and_matches_the_checked_in_file()
    {
        Assert.All(PgSchema.Statements(), s => Assert.True(s.Contains("IF NOT EXISTS") || s.StartsWith("COMMENT"), s));
        var file = File.ReadAllText(Path.Combine(FindRoot("db"), "schema.sql"));
        foreach (var (t, _) in PgSchema.Tables) Assert.Contains($"CREATE TABLE IF NOT EXISTS {t} ", file);
    }

    private static string FindRoot(string rel)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = start;
            while (dir is not null && !Directory.Exists(Path.Combine(dir, rel))) dir = Path.GetDirectoryName(dir);
            if (dir is not null) return Path.Combine(dir, rel);
        }
        throw new DirectoryNotFoundException(rel);
    }
}
