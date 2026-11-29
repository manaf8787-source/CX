using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;
using PsiCx.Domain;

namespace PsiCx.Api.Controllers;

/// <summary>The close-the-loop call list (29 Nov): the rows, the interview, a "no answer", the re-survey score.</summary>
[ApiController]
[Route("api/v1/close-the-loop")]
public sealed class CloseLoopController(CloseLoopService loop, ICurrentUser me) : ControllerBase
{
    public sealed record InterviewRequest(string ReasonCode, string Outcome, string? Notes, string? ResurveyOn);
    public sealed record ResurveyRequest(int SecondScore);
    public sealed record ImportRequest(List<CloseLoopItem> Items);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] EnvId? env, CancellationToken ct) => this.ToActionResult(await loop.ListAsync(me.Actor, env, ct));

    [HttpPost("{id}/interview")]
    public async Task<IActionResult> Interview(string id, [FromBody] InterviewRequest b, CancellationToken ct) =>
        this.ToActionResult(await loop.InterviewAsync(me.Actor, id, b.ReasonCode, b.Outcome, b.Notes, b.ResurveyOn, ct));

    [HttpPost("{id}/no-answer")]
    public async Task<IActionResult> NoAnswer(string id, CancellationToken ct) => this.ToActionResult(await loop.NoAnswerAsync(me.Actor, id, ct));

    [HttpPost("{id}/resurvey")]
    public async Task<IActionResult> Resurvey(string id, [FromBody] ResurveyRequest b, CancellationToken ct) => this.ToActionResult(await loop.ResurveyAsync(me.Actor, id, b.SecondScore, ct));

    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] ImportRequest b, CancellationToken ct)
    {
        var r = await loop.ImportAsync(me.Actor, b.Items ?? [], ct);
        return r.IsOk ? Ok(new { imported = r.Value }) : this.ToActionResult(r);
    }
}
