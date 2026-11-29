using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PsiCx.Domain;

namespace PsiCx.Application;

/// <summary>
/// The session token the web app sends with every call (Authorization: Bearer ...). Signed with a secret key (HMAC-SHA256), so nobody can make or change one.
/// It only says who the person is and until when; the person's role is read from the directory on every call, so a role change or a deactivation takes effect at once.
/// Built on the .NET library alone, no extra package. [Proposed] Replaced by the company sign-in (SSO) token later without touching the rest.
/// </summary>
public sealed class SessionTokens
{
    public const int MinKeyLength = 32;
    private readonly byte[] _key;
    private readonly IClock _clock;
    public TimeSpan Lifetime { get; }

    public SessionTokens(string key, IClock clock, TimeSpan lifetime)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length < MinKeyLength) throw new ArgumentException($"The session key needs at least {MinKeyLength} characters.");
        _key = Encoding.UTF8.GetBytes(key);
        _clock = clock;
        Lifetime = lifetime;
    }

    private sealed record Payload(string U, long Exp);

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[]? FromB64(string s)
    {
        try
        {
            var t = s.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(t + new string('=', (4 - t.Length % 4) % 4));
        }
        catch (FormatException) { return null; }
    }

    private string Sign(string body) => B64(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(body)));

    public (string Token, DateTimeOffset ExpiresAt) Issue(string userId)
    {
        var exp = _clock.UtcNow + Lifetime;
        var body = B64(JsonSerializer.SerializeToUtf8Bytes(new Payload(userId, exp.ToUnixTimeSeconds())));
        return ($"{body}.{Sign(body)}", exp);
    }

    /// <summary>The person's id, or null when the token is not ours, was changed, or has run out.</summary>
    public string? Verify(string? token)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 2 }) return null;
        var expected = Encoding.ASCII.GetBytes(Sign(parts[0]));
        if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(parts[1]))) return null;
        var raw = FromB64(parts[0]);
        if (raw is null) return null;
        try
        {
            var p = JsonSerializer.Deserialize<Payload>(raw);
            return p is null || string.IsNullOrEmpty(p.U) || DateTimeOffset.FromUnixTimeSeconds(p.Exp) <= _clock.UtcNow ? null : p.U;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Turns something the person presents (a company sign-in token, a one-time code) into a verified email, or null. The only part that changes when SSO arrives.</summary>
public interface IIdentityVerifier
{
    Task<string?> VerifyAsync(string credential, CancellationToken ct = default);
}

/// <summary>Production default until SSO exists: nobody can sign in this way (the invitation link still works).</summary>
public sealed class NoIdentityVerifier : IIdentityVerifier
{
    public Task<string?> VerifyAsync(string credential, CancellationToken ct = default) => Task.FromResult<string?>(null);
}

/// <summary>DEVELOPMENT ONLY: the credential is the email itself, so the web app can be tried end to end on a laptop.</summary>
public sealed class DevIdentityVerifier : IIdentityVerifier
{
    public Task<string?> VerifyAsync(string credential, CancellationToken ct = default) => Task.FromResult<string?>(string.IsNullOrWhiteSpace(credential) ? null : credential.Trim());
}

public sealed record SignedIn(string Token, DateTimeOffset ExpiresAt, PortalUser User);

public sealed class AuthService(IUserStore users, UserService userService, AuditService audit, SessionTokens tokens, IIdentityVerifier identity)
{
    /// <summary>The first sign-in: the invitation link. The person becomes active and gets a session.</summary>
    public async Task<ServiceResult<SignedIn>> AcceptInviteAsync(string code, string? name, CancellationToken ct = default)
    {
        var r = await userService.AcceptInviteAsync(code, name, ct);
        if (!r.IsOk) return ServiceResult<SignedIn>.Fail(r.Error!.Value, r.Message!);
        var (token, exp) = tokens.Issue(r.Value!.Id);
        return ServiceResult<SignedIn>.Ok(new SignedIn(token, exp, r.Value));
    }

    /// <summary>Later sign-ins: the verifier proves the email, and the person must still be an active member of the directory.</summary>
    public async Task<ServiceResult<SignedIn>> SignInAsync(string? credential, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(credential)) return ServiceResult<SignedIn>.Fail(Failure.Invalid, "Sign-in details are needed.");
        var email = await identity.VerifyAsync(credential, ct);
        if (email is null) return ServiceResult<SignedIn>.Fail(Failure.Unauthenticated, "Sign-in did not work.");
        var user = await users.GetByEmailAsync(email, ct);
        // The same answer for "no such person" and "not active": the screen never tells who is in the directory.
        if (user is null || user.Status != UserStatus.Active) return ServiceResult<SignedIn>.Fail(Failure.Unauthenticated, "Sign-in did not work.");
        await audit.RecordAsync(new Actor(user.Id, user.Email, user.RoleId, user.EnvId), AuditKind.SignIn, new Bi("Signed in", "تسجيل الدخول"), "/login", ct);
        var (token, exp) = tokens.Issue(user.Id);
        return ServiceResult<SignedIn>.Ok(new SignedIn(token, exp, user));
    }

    /// <summary>Who the token belongs to, as an actor. Null when the token is bad, or the person was deactivated or removed since.</summary>
    public async Task<(Actor Actor, PortalUser User)?> ActorForAsync(string? token, CancellationToken ct = default)
    {
        var id = tokens.Verify(token);
        if (id is null) return null;
        var user = await users.GetAsync(id, ct);
        if (user is null || user.Status != UserStatus.Active) return null;
        return (new Actor(user.Id, user.Email, user.RoleId, user.EnvId), user);
    }

    public async Task SignOutAsync(Actor actor, CancellationToken ct = default)
        => await audit.RecordAsync(actor, AuditKind.SignOut, new Bi("Signed out", "تسجيل الخروج"), "/", ct);
}
