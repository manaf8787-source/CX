using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;

namespace PsiCx.Api.Controllers;

/// <summary>
/// 30 Nov (owner): the product apps (PSI Wallet first) send their events here; the portal puts them on the person's timeline, decides on a
/// survey and sends it. The app signs with its key (header X-Product-Key, config Integrations:ProductApps:{product}:Key) and is only told
/// that the event was received (200, or 200 with duplicate = true for a replay).
/// </summary>
[ApiController]
[Route("api/v1/products")]
public sealed class ProductEventsController(ProductEventService events, IConfiguration config) : ControllerBase
{
    [HttpPost("{product}/events")]
    public async Task<IActionResult> Receive(string product, [FromBody] ProductEvent body, CancellationToken ct)
    {
        if (!ProductKeys.Allowed(config, Request, product)) return StatusCode(401, new ProblemDetails { Status = 401, Title = "A product key is needed." });
        return this.ToActionResult(await events.ReceiveAsync(product, body, ct));
    }
}

/// <summary>A product app's key (header X-Product-Key) against Integrations:ProductApps:{product}:Key, compared in constant time. [Proposed: a service account later]</summary>
public static class ProductKeys
{
    public static bool Allowed(IConfiguration config, HttpRequest request, string product)
    {
        var key = config[$"Integrations:ProductApps:{product.ToLowerInvariant()}:Key"];
        var given = request.Headers["X-Product-Key"].ToString();
        return !string.IsNullOrEmpty(key) && given.Length == key.Length &&
               System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(key));
    }
}

/// <summary>30 Nov: every hour, the waits worked out from the Wallet's events (signals) and the relationship NPS that has come due.</summary>
public sealed class WalletWatchWorker(WalletWatchService watch, ILogger<WalletWatchWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await watch.RunAsync(stoppingToken); }
            catch (Exception x) when (x is not OperationCanceledException) { log.LogError(x, "Wallet watch failed"); }
        }
    }
}
