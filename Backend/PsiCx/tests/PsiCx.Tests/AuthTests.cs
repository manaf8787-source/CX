using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

public class AuthTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private static readonly Actor Super = new("u-admin", "admin@psi.sample", Admin);

    private sealed record Rig(AuthService Auth, UserService Users, IUserStore Store, FakeClock Clock, SessionTokens Tokens, IAuditStore AuditStore);

    private static async Task<Rig> Make(IIdentityVerifier? verifier = null)
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero));
        var store = new InMemoryUserStore();
        var roles = new InMemoryCustomRoleStore();
        await SampleDirectory.SeedAsync(store, roles);
        var auditStore = new InMemoryAuditStore();
        var audit = new AuditService(auditStore, clock);
        var users = new UserService(store, roles, audit, clock);
        var tokens = new SessionTokens(Key, clock, TimeSpan.FromHours(12));
        return new Rig(new AuthService(store, users, audit, tokens, verifier ?? new DevIdentityVerifier()), users, store, clock, tokens, auditStore);
    }

    [Fact]
    public void A_token_names_the_person_until_it_runs_out_and_a_changed_or_foreign_token_names_nobody()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero));
        var t = new SessionTokens(Key, clock, TimeSpan.FromHours(12));
        var (token, exp) = t.Issue("u-1");
        Assert.Equal("u-1", t.Verify(token));
        Assert.Equal(clock.Now.AddHours(12), exp);

        var parts = token.Split('.');
        Assert.Null(t.Verify(parts[0] + "." + parts[1][..^2] + "AA"));                  // signature changed
        Assert.Null(t.Verify(Convert.ToBase64String("{\"U\":\"u-2\",\"Exp\":9999999999}"u8.ToArray()).TrimEnd('=') + "." + parts[1])); // another person, same signature
        Assert.Null(new SessionTokens("another-key-another-key-another-key!", clock, TimeSpan.FromHours(12)).Verify(token));       // other server key
        Assert.Null(t.Verify(null)); Assert.Null(t.Verify("")); Assert.Null(t.Verify("abc")); Assert.Null(t.Verify("a.b.c"));

        clock.Advance(TimeSpan.FromHours(11));
        Assert.Equal("u-1", t.Verify(token));
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Null(t.Verify(token));                                                   // expired
    }

    [Fact]
    public void The_key_must_be_long_enough()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        try { _ = new SessionTokens("short", clock, TimeSpan.FromHours(1)); Assert.True(false, "a short key was accepted"); }
        catch (ArgumentException) { }
    }

    [Fact]
    public async Task Signing_in_gives_a_session_for_an_active_person_and_is_audited()
    {
        var r = await Make();
        var admin = (await r.Store.ListAsync()).First(u => u.RoleId == Admin);
        var res = await r.Auth.SignInAsync(admin.Email.ToUpperInvariant());
        Assert.True(res.IsOk);
        Assert.Equal(admin.Id, res.Value!.User.Id);
        var who = await r.Auth.ActorForAsync(res.Value.Token);
        Assert.Equal(admin.Id, who!.Value.Actor.UserId);
        Assert.Equal(Admin, who.Value.Actor.Role);
        Assert.Equal(1, (await r.AuditStore.QueryAsync(new AuditQuery(Kind: AuditKind.SignIn))).Total);
    }

    [Fact]
    public async Task Unknown_invited_and_deactivated_people_all_get_the_same_refusal()
    {
        var r = await Make();
        var invited = (await r.Users.InviteAsync(Super, "new@psi.test", "New", Cxteam, null, null)).Value!;
        var active = (await r.Store.ListAsync()).First(u => u.Status == UserStatus.Active && u.RoleId != Admin);
        await r.Users.DeactivateAsync(Super, active.Id);

        var a = await r.Auth.SignInAsync("nobody@psi.test");
        var b = await r.Auth.SignInAsync(invited.User.Email);
        var c = await r.Auth.SignInAsync(active.Email);
        foreach (var x in new[] { a, b, c }) { Assert.Equal(Failure.Unauthenticated, x.Error); }
        Assert.Equal(a.Message, b.Message); Assert.Equal(b.Message, c.Message);          // the screen never tells who is in the directory
        Assert.Equal(Failure.Invalid, (await r.Auth.SignInAsync("  ")).Error);
    }

    [Fact]
    public async Task With_no_identity_verifier_nobody_signs_in_that_way()
    {
        var r = await Make(new NoIdentityVerifier());
        var admin = (await r.Store.ListAsync()).First(u => u.RoleId == Admin);
        Assert.Equal(Failure.Unauthenticated, (await r.Auth.SignInAsync(admin.Email)).Error);
    }

    [Fact]
    public async Task The_invitation_link_activates_the_person_and_signs_them_in_once()
    {
        var r = await Make();
        var inv = (await r.Users.InviteAsync(Super, "new@psi.test", "New", Cxteam, null, null)).Value!;
        var res = await r.Auth.AcceptInviteAsync(inv.Token, "Nadia");
        Assert.True(res.IsOk);
        Assert.Equal(UserStatus.Active, res.Value!.User.Status);
        Assert.Equal("Nadia", res.Value.User.Name);
        Assert.Equal(res.Value.User.Id, (await r.Auth.ActorForAsync(res.Value.Token))!.Value.Actor.UserId);
        Assert.Equal(Failure.NotFound, (await r.Auth.AcceptInviteAsync(inv.Token, null)).Error);   // the code is spent
    }

    [Fact]
    public async Task A_token_stops_working_the_moment_the_person_is_deactivated()
    {
        var r = await Make();
        var person = (await r.Store.ListAsync()).First(u => u.Status == UserStatus.Active && u.RoleId == Cxteam);
        var token = (await r.Auth.SignInAsync(person.Email)).Value!.Token;
        Assert.NotNull(await r.Auth.ActorForAsync(token));
        await r.Users.DeactivateAsync(Super, person.Id);
        Assert.Null(await r.Auth.ActorForAsync(token));
    }

    [Fact]
    public async Task A_role_change_shows_in_the_very_next_call_because_the_role_is_not_inside_the_token()
    {
        var r = await Make();
        var person = (await r.Store.ListAsync()).First(u => u.Status == UserStatus.Active && u.RoleId == Cxteam);
        var token = (await r.Auth.SignInAsync(person.Email)).Value!.Token;
        await r.Users.ChangeRoleAsync(Super, person.Id, Teamlead, null, person.EnvId ?? EnvId.Auh);
        Assert.Equal(Teamlead, (await r.Auth.ActorForAsync(token))!.Value.Actor.Role);
    }
}
