using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

/// <summary>
/// The AI call center (BrightCall, 26 Nov). Daily totals in, one Overview out, plus the per-call events the portal acts on. CX manager and CX team.
/// The outcome mapping is the "brightcall_mapping" setting (CX manager edits, every change audited).
/// </summary>
[ApiController]
[Route("api/v1/ai-calls")]
public sealed class AiCallsController(AiCallService calls, CampaignLinkService campaignLinks, MarketingAiCampaignService marketingAi, ContactRepeatService repeats, ICurrentUser me) : ControllerBase
{
    /// <summary>"kinds" is a comma list of marketing, cx_interview, hr, test, or "all". Left out, it means the customer campaigns (marketing and CX interviews).</summary>
    private static IReadOnlyList<CampaignKind>? Kinds(string? kinds)
    {
        if (string.IsNullOrWhiteSpace(kinds)) return null;
        if (kinds.Trim().Equals("all", StringComparison.OrdinalIgnoreCase)) return Enum.GetValues<CampaignKind>();
        var list = new List<CampaignKind>();
        foreach (var k in kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var norm = k.Replace("_", "");
            if (!Enum.TryParse<CampaignKind>(norm, true, out var v)) return [];
            list.Add(v);
        }
        return list;
    }

    /// <summary>A "kinds" value that names no campaign type is refused, not read as the default.</summary>
    private IActionResult? BadKinds(string? kinds) =>
        !string.IsNullOrWhiteSpace(kinds) && Kinds(kinds) is { Count: 0 } ? BadRequest(new { error = "kinds is a comma list of marketing, cx_interview, hr, test, or all." }) : null;

    /// <summary>The hourly and nightly refresh: the complete daily rows and extras of the range.</summary>
    [HttpPut("daily")]
    public async Task<IActionResult> Daily([FromBody] AiCallSync b, CancellationToken ct) => this.ToActionResult(await calls.SyncDailyAsync(me.Actor, b, ct));

    [HttpPut("campaigns")]
    public async Task<IActionResult> Campaigns([FromBody] List<AiCampaignTotals> b, CancellationToken ct) => this.ToActionResult(await calls.SyncCampaignsAsync(me.Actor, b, ct));

    /// <summary>The whole Overview: the last N days (default 30) or a from-to range (both days included, Gulf time), environment, campaign and campaign types.</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> Summary([FromQuery] int? days, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] EnvId? env, [FromQuery] string? kinds, [FromQuery] string? campaign, CancellationToken ct) =>
        BadKinds(kinds) ?? this.ToActionResult(await calls.SummaryAsync(me.Actor, days ?? 30, env, campaign, from, to, Kinds(kinds), ct));

    /// <summary>Every campaign that arrived with its type and link; customer campaigns with no link are counted as the warning.</summary>
    [HttpGet("campaign-links")]
    public async Task<IActionResult> Links(CancellationToken ct) => this.ToActionResult(await campaignLinks.LinksAsync(me.Actor, ct));

    /// <summary>The AI calling numbers of one portal campaign (a Marketing code or a Close the loop campaign id). Budget and CRM leads, when given, give the cost per lead with the AI included.</summary>
    [HttpGet("linked")]
    public async Task<IActionResult> Linked([FromQuery] string linkedTo, [FromQuery] int? days, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] decimal? budget, [FromQuery] int? crmLeads, CancellationToken ct) =>
        this.ToActionResult(await campaignLinks.LinkedAsync(me.Actor, linkedTo, days ?? 30, from, to, budget, crmLeads, ct));

    /// <summary>The AI outbound campaigns for the Marketing campaign menu and the audit: each by its own name with the main readings (CX roles, Marketing and the Internal Audit and Marketing Lead).</summary>
    [HttpGet("marketing-campaigns")]
    public async Task<IActionResult> MarketingCampaigns([FromQuery] int? days, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        this.ToActionResult(await marketingAi.ListAsync(me.Actor, days ?? 30, from, to, ct));

    /// <summary>The attempt log (AI calls from BrightCall, messages from the marketing platform) that feeds Repeat contacts.</summary>
    [HttpPost("touches")]
    public async Task<IActionResult> Touches([FromBody] List<TouchIn> b, CancellationToken ct) => this.ToActionResult(await repeats.IngestAsync(me.Actor, b, ct));

    [HttpGet("repeats/summary")]
    public async Task<IActionResult> RepeatSummary([FromQuery] int? days, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] EnvId? env, [FromQuery] string? kinds, [FromQuery] string? campaign, CancellationToken ct) =>
        BadKinds(kinds) ?? this.ToActionResult(await repeats.SummaryAsync(me.Actor, days ?? 30, from, to, env, Kinds(kinds), campaign, ct));

    [HttpGet("repeats")]
    public async Task<IActionResult> Repeats([FromQuery] int? days, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] EnvId? env, [FromQuery] string? kinds, [FromQuery] string? campaign,
        [FromQuery] int min = 2, [FromQuery] int page = 1, [FromQuery] int size = 20, CancellationToken ct = default) =>
        BadKinds(kinds) ?? this.ToActionResult(await repeats.ListAsync(me.Actor, days ?? 30, from, to, env, Kinds(kinds), campaign, min, page, size, ct));

    [HttpGet("repeats/{crmContactId}")]
    public async Task<IActionResult> RepeatDetail(string crmContactId, [FromQuery] int? days, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? kinds, CancellationToken ct) =>
        BadKinds(kinds) ?? this.ToActionResult(await repeats.DetailAsync(me.Actor, crmContactId, days ?? 30, from, to, Kinds(kinds), ct));

    [HttpGet("outcomes")]
    public async Task<IActionResult> Outcomes(CancellationToken ct) => this.ToActionResult(await calls.OutcomesAsync(me.Actor, ct));

    /// <summary>A per-call event from BrightCall (survey candidate or complaint). Any other call is answered with action "ignored".</summary>
    [HttpPost("events")]
    public async Task<IActionResult> Event([FromBody] BrightcallCall b, CancellationToken ct) => this.ToActionResult(await calls.EventAsync(me.Actor, b, ct));

    [HttpGet("events")]
    public async Task<IActionResult> Events([FromQuery] string? personId, [FromQuery] EnvId? env, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct) =>
        this.ToActionResult(await calls.EventsAsync(me.Actor, personId, env, from, to, ct));
}
