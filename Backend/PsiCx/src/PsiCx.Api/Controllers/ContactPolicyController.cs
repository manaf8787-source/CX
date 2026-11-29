using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Rules;

namespace PsiCx.Api.Controllers;

/// <summary>Survey contact policy (Survey-Contact-Policy-Backend-Spec.md part A, section 4), and the product apps' definitions and answers.</summary>
[ApiController]
[Route("api/v1/surveys")]
public sealed class ContactPolicyController(ContactPolicyService policy, SurveyAppService apps, ICurrentUser me, IConfiguration config) : ControllerBase
{
    public sealed record PutRequest(ContactPolicy Policy, int ExpectedVersion);
    public sealed record PreviewRequest(ContactPolicy Policy);

    [HttpGet("contact-policy")]
    public async Task<IActionResult> Get(CancellationToken ct) => this.ToActionResult(await policy.GetAsync(me.Actor, ct));

    /// <summary>Super admin and Admin only; validated (spec 1 ranges); a new version and a ContactPolicyChanged audit line with the diff.</summary>
    [HttpPut("contact-policy")]
    public async Task<IActionResult> Put([FromBody] PutRequest b, CancellationToken ct) => this.ToActionResult(await policy.PutAsync(me.Actor, b.Policy, b.ExpectedVersion, ct));

    [HttpGet("contact-policy/versions")]
    public async Task<IActionResult> Versions(CancellationToken ct) => this.ToActionResult(await policy.VersionsAsync(me.Actor, ct));

    [HttpPost("contact-policy/preview")]
    public async Task<IActionResult> Preview([FromBody] PreviewRequest b, CancellationToken ct) => this.ToActionResult(await policy.PreviewAsync(me.Actor, b.Policy, ct));

    [HttpGet("send-log")]
    public async Task<IActionResult> SendLog([FromQuery] string? product, [FromQuery] ContactReason? reason, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct) =>
        this.ToActionResult(await policy.SendLogAsync(me.Actor, product, reason, from, to, ct));

    /// <summary>A product app's key (header X-Product-Key) against Integrations:ProductApps:{product}:Key. [Proposed: a service account later]</summary>
    private bool AppAllowed(string product)
    {
        var key = config[$"Integrations:ProductApps:{product.ToLowerInvariant()}:Key"];
        var given = Request.Headers["X-Product-Key"].ToString();
        return !string.IsNullOrEmpty(key) && given.Length == key.Length &&
               System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(key));
    }

    /// <summary>The questions for in-app rendering; cacheable (ETag, If-None-Match gives 304).</summary>
    [HttpGet("definitions/{product}/{moment}")]
    public async Task<IActionResult> Definition(string product, string moment, CancellationToken ct)
    {
        if (!AppAllowed(product)) return StatusCode(401, new ProblemDetails { Status = 401, Title = "A product key is needed." });
        var r = await apps.DefinitionAsync(product, moment, ct);
        if (!r.IsOk) return this.ToActionResult(r);
        var tag = $"\"{r.Value!.ETag}\"";
        if (Request.Headers.IfNoneMatch.ToString() == tag) return StatusCode(304);
        Response.Headers.ETag = tag;
        return Ok(r.Value);
    }

    /// <summary>In-app answers, idempotent on answerId; late uploads accepted (spec 8).</summary>
    [HttpPost("answers")]
    public async Task<IActionResult> Answer([FromBody] AppAnswer b, CancellationToken ct)
    {
        if (!AppAllowed(b.Product.ToString())) return StatusCode(401, new ProblemDetails { Status = 401, Title = "A product key is needed." });
        return this.ToActionResult(await apps.AnswerAsync(b, ct));
    }
}
