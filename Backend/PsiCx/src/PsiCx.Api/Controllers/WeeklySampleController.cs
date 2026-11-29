using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;

namespace PsiCx.Api.Controllers;

/// <summary>The AI team's weekly sample (29 Nov): this week's rows, a verdict, the pass rates, and the weekly load.</summary>
[ApiController]
[Route("api/v1/weekly-sample")]
public sealed class WeeklySampleController(WeeklySampleService sample, ICurrentUser me) : ControllerBase
{
    public sealed record VerdictRequest(bool Right);
    public sealed record ImportRequest(List<JsonElement> Items);

    [HttpGet]
    public async Task<IActionResult> Current(CancellationToken ct) => this.ToActionResult(await sample.CurrentAsync(me.Actor, ct));

    [HttpPost("{id}/verdict")]
    public async Task<IActionResult> Judge(string id, [FromBody] VerdictRequest b, CancellationToken ct) => this.ToActionResult(await sample.JudgeAsync(me.Actor, id, b.Right, ct));

    /// <summary>?base=1:97,2:94 gives each agent's figure before this week's verdicts.</summary>
    [HttpGet("pass-rates")]
    public async Task<IActionResult> PassRates([FromQuery] string? @base, CancellationToken ct)
    {
        var map = new Dictionary<int, int?>();
        foreach (var part in (@base ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split(':');
            if (kv.Length == 2 && int.TryParse(kv[0], out var a)) map[a] = int.TryParse(kv[1], out var v) ? v : null;
        }
        return this.ToActionResult(await sample.PassRatesAsync(me.Actor, map, ct));
    }

    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] ImportRequest b, CancellationToken ct)
    {
        var r = await sample.ImportAsync(me.Actor, b.Items ?? [], ct);
        return r.IsOk ? Ok(new { imported = r.Value }) : this.ToActionResult(r);
    }
}
