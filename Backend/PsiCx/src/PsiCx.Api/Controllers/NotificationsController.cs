using Microsoft.AspNetCore.Mvc;
using PsiCx.Application;

namespace PsiCx.Api.Controllers;

/// <summary>The signed-in person's notifications (29 Nov).</summary>
[ApiController]
[Route("api/v1/notifications")]
public sealed class NotificationsController(NotificationService notifications, ICurrentUser me) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Mine(CancellationToken ct) => this.ToActionResult(await notifications.MineAsync(me.Actor, ct));

    [HttpPost("{id}/read")]
    public async Task<IActionResult> Read(string id, CancellationToken ct) => this.ToActionResult(await notifications.MarkReadAsync(me.Actor, id, ct));

    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken ct) => this.ToActionResult(await notifications.MarkReadAsync(me.Actor, null, ct));
}

public sealed class NotificationWorker(NotificationService notifications, ILogger<NotificationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await notifications.RunAsync(stoppingToken); }
            catch (Exception x) when (x is not OperationCanceledException) { log.LogError(x, "Notification run failed"); }
        }
    }
}
