using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;

namespace PsiCx.Api.Controllers;

/// <summary>Sign-in for the web app. The answer carries a session token to send as "Authorization: Bearer ..." on every later call.</summary>
[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(AuthService auth, IUserStore users, ICurrentUser me) : ControllerBase
{
    public sealed record AcceptRequest(string Code, string? Name);
    public sealed record SignInRequest(string Credential);
    public sealed record SessionDto(string Token, DateTimeOffset ExpiresAt, UserDto User);

    private static ServiceResult<SessionDto> Dto(ServiceResult<SignedIn> r)
        => r.IsOk ? ServiceResult<SessionDto>.Ok(new SessionDto(r.Value!.Token, r.Value.ExpiresAt, UserDto.From(r.Value.User))) : ServiceResult<SessionDto>.Fail(r.Error!.Value, r.Message!);

    /// <summary>The invitation link (first sign-in).</summary>
    [HttpPost("accept")]
    public async Task<IActionResult> Accept([FromBody] AcceptRequest b, CancellationToken ct) => this.ToActionResult(Dto(await auth.AcceptInviteAsync(b.Code ?? "", b.Name, ct)));

    /// <summary>Later sign-ins. The credential is whatever the identity verifier understands (the company sign-in token; in Development, the email).</summary>
    [HttpPost("sign-in")]
    public async Task<IActionResult> SignIn([FromBody] SignInRequest b, CancellationToken ct) => this.ToActionResult(Dto(await auth.SignInAsync(b.Credential, ct)));

    /// <summary>Who am I: the person behind the token (the web app calls this on load to restore the session).</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        if (me.Actor is not { } a) return Unauthorized();
        var u = await users.GetAsync(a.UserId, ct);
        return u is null ? Unauthorized() : Ok(UserDto.From(u));
    }

    [HttpPost("sign-out")]
    public async Task<IActionResult> SignOut(CancellationToken ct)
    {
        if (me.Actor is not { } a) return Unauthorized();
        await auth.SignOutAsync(a, ct);
        return NoContent();
    }
}
