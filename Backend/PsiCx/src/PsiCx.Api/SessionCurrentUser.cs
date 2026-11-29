using PsiCx.Application;

namespace PsiCx.Api;

/// <summary>
/// Reads "Authorization: Bearer ..." once per call, checks it (signature, expiry, person still active) and keeps the actor for the controllers.
/// In Development a call with no token may still use the X-Dev-* headers (see <see cref="DevCurrentUser"/>).
/// </summary>
public sealed class SessionMiddleware(RequestDelegate next)
{
    public const string ItemKey = "psicx.actor";

    public async Task InvokeAsync(HttpContext ctx, AuthService auth)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            if (await auth.ActorForAsync(header["Bearer ".Length..].Trim(), ctx.RequestAborted) is { } who)
                ctx.Items[ItemKey] = who.Actor;
        await next(ctx);
    }
}

public sealed class SessionCurrentUser(IHttpContextAccessor http, IHostEnvironment env) : ICurrentUser
{
    public Actor? Actor
    {
        get
        {
            if (http.HttpContext?.Items[SessionMiddleware.ItemKey] is Actor a) return a;
            return env.IsDevelopment() ? new DevCurrentUser(http).Actor : null;
        }
    }
}
