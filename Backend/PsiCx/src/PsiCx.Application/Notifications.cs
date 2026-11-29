using System.Security.Cryptography;
using System.Text;
using PsiCx.Domain;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

public interface INotificationStore
{
    /// <summary>False when this person already has a notification with this key.</summary>
    Task<bool> TryAddAsync(Notification n, CancellationToken ct = default);
    Task<IReadOnlyList<Notification>> MineAsync(string userId, CancellationToken ct = default);
    Task SaveAsync(IReadOnlyList<Notification> items, CancellationToken ct = default);
}

/// <summary>Email or push for a notification. External; until connected the notification is in the portal only.</summary>
public interface INotificationSender
{
    Task<SendOutcome> SendAsync(PortalUser user, Notification n, CancellationToken ct = default);
}

public sealed class NoNotificationSender : INotificationSender
{
    public Task<SendOutcome> SendAsync(PortalUser user, Notification n, CancellationToken ct = default) => Task.FromResult(SendOutcome.NotConfigured);
}

public sealed record NotificationPage(int Unread, IReadOnlyList<Notification> Items);

/// <summary>
/// In-app notifications and the scheduled job behind them (29 Nov) [Proposed]. Every run, for each active person with My inbox:
/// a notification for each inbox row seen for the first time; one when a row goes past its date; and, for a row of another role that is
/// more than <see cref="EscalateAfterDaysLate"/> days late, one escalation to the CX manager. At 07:00 Gulf time, the daily brief with the
/// day's numbers. Idempotent: each (person, key) is notified once. The approval clock, the 60-day check and the case steps all reach people
/// this way, because each engine already puts its due rows into My inbox.
/// </summary>
public sealed class NotificationService(INotificationStore store, IUserStore users, InboxService inbox, INotificationSender sender, IClock clock)
{
    public const int EscalateAfterDaysLate = 2;
    private static readonly TimeSpan Gulf = TimeSpan.FromHours(4);

    private static string IdOf(string userId, string key) =>
        "ntf-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}|{key}")))[..20].ToLowerInvariant();

    private async Task<bool> Add(PortalUser u, NotificationKind kind, Bi text, string target, string key, CancellationToken ct)
    {
        var n = new Notification(IdOf(u.Id, key), u.Id, kind, text, target, key, clock.UtcNow);
        if (!await store.TryAddAsync(n, ct)) return false;
        await sender.SendAsync(u, n, ct);
        return true;
    }

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var local = now + Gulf;
        var made = 0;
        var people = (await users.ListAsync(ct)).Where(u => u.Status == UserStatus.Active).ToList();
        var managers = people.Where(u => u.RoleId == RoleId.Cxmgr).ToList();
        foreach (var u in people)
        {
            if (!PageAccess.CanOpenPage(u.RoleId, "/inbox")) continue;
            var r = await inbox.MineAsync(new Actor(u.Id, u.Email, u.RoleId, u.EnvId), ct);
            if (!r.IsOk) continue;
            var items = r.Value!;
            foreach (var i in items)
            {
                if (await Add(u, NotificationKind.InboxNew, i.Text, i.Target, $"new|{i.Id}", ct)) made++;
                if (i.DaysLeft is < 0)
                {
                    if (await Add(u, NotificationKind.Overdue, new Bi($"Past its date: {i.Text.En}", $"تجاوز موعده: {i.Text.Ar}"), i.Target, $"overdue|{i.Id}", ct)) made++;
                    if (i.DaysLeft < -EscalateAfterDaysLate && u.RoleId != RoleId.Cxmgr)
                        foreach (var m in managers)
                            if (await Add(m, NotificationKind.Escalation, new Bi($"Late with {u.Name} ({-i.DaysLeft} days): {i.Text.En}", $"متأخر لدى {u.Name} ({-i.DaysLeft} يوم): {i.Text.Ar}"), i.Target, $"esc|{u.Id}|{i.Id}", ct)) made++;
                }
            }
            if (local.Hour >= 7)
            {
                var (total, urgent) = InboxService.Stats(items);
                var late = items.Count(i => i.DaysLeft is < 0);
                var dueToday = items.Count(i => i.DaysLeft == 0);
                if (await Add(u, NotificationKind.DailyBrief,
                        new Bi($"Your day: {total} items in My inbox, {urgent} urgent, {dueToday} due today, {late} late.", $"يومك: {total} عناصر في صندوقي، {urgent} عاجلة، {dueToday} مستحقة اليوم، {late} متأخرة."),
                        "/inbox", $"brief|{DateOnly.FromDateTime(local.UtcDateTime):yyyy-MM-dd}", ct)) made++;
            }
        }
        return made;
    }

    public async Task<ServiceResult<NotificationPage>> MineAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<NotificationPage>.Fail(Failure.Unauthenticated, "Sign in first.");
        var all = (await store.MineAsync(actor.UserId, ct)).OrderByDescending(n => n.CreatedAt).ToList();
        return ServiceResult<NotificationPage>.Ok(new NotificationPage(all.Count(n => n.ReadAt is null), all.Take(100).ToList()));
    }

    public async Task<ServiceResult<int>> MarkReadAsync(Actor? actor, string? id, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<int>.Fail(Failure.Unauthenticated, "Sign in first.");
        var now = clock.UtcNow;
        var mine = (await store.MineAsync(actor.UserId, ct)).Where(n => n.ReadAt is null && (id is null || n.Id == id)).Select(n => n with { ReadAt = now }).ToList();
        if (id is not null && mine.Count == 0) return ServiceResult<int>.Fail(Failure.NotFound, "No such unread notification.");
        await store.SaveAsync(mine, ct);
        return ServiceResult<int>.Ok(mine.Count);
    }
}
