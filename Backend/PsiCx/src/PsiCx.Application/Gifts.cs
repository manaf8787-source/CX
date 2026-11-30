using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

public interface IGiftStore
{
    Task<IReadOnlyList<GiftItem>> ItemsAsync(CancellationToken ct = default);
    Task<GiftItem> AddItemAsync(Func<string, GiftItem> build, CancellationToken ct = default);
    Task<IReadOnlyList<StockMove>> MovesAsync(CancellationToken ct = default);
    Task<StockMove> AddMoveAsync(Func<string, StockMove> build, CancellationToken ct = default);
    Task<IReadOnlyList<Gift>> GiftsAsync(CancellationToken ct = default);
    Task<Gift?> GetAsync(string id, CancellationToken ct = default);
    Task<Gift> AddAsync(Func<string, Gift> build, CancellationToken ct = default);
    /// <summary>Replaces the gift only when its status is still the expected one (two people act on the same request).</summary>
    Task<bool> TryReplaceAsync(Gift next, GiftStatus expected, CancellationToken ct = default);
    /// <summary>29 Nov: an item's name, nature, value, warning level or archive flag.</summary>
    Task UpdateItemAsync(GiftItem item, CancellationToken ct = default);
    /// <summary>29 Nov: adds a gift under the id the screen already shows; false if the id is taken.</summary>
    Task<bool> AddExactAsync(Gift gift, CancellationToken ct = default);
    /// <summary>29 Nov: one-time move of what the screens kept (ids kept); existing ids are left alone.</summary>
    Task ImportAsync(IReadOnlyList<GiftItem> items, IReadOnlyList<StockMove> moves, IReadOnlyList<Gift> gifts, CancellationToken ct = default);
}

/// <summary>The email to the Administration team. The real one is built with the platform's mail service; until then nothing is sent.</summary>
public interface IGiftMailer
{
    Task SendAsync(Gift gift, GiftItem item, string to, CancellationToken ct = default);
}

public sealed class NoGiftMailer : IGiftMailer
{
    public Task SendAsync(Gift gift, GiftItem item, string to, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>29 Nov: ItemId may be empty while the request waits (the CX manager picks the gift when approving); Id keeps the screen's id.</summary>
public sealed record NewGiftRequest(
    string? PersonId, string FullName, string ItemId, int Qty, GiftReason Reason, string? Justification, string? RelatedRef,
    Bi? CaseTitle, IReadOnlyList<Bi>? CaseFacts, Bi? TeamNote, string? Where, string? Id = null);

/// <summary>29 Nov: the sender may still change the gift, the quantity and the name the customer is known by.</summary>
public sealed record SendDetails(string Phone, string? Email, ContactMethod ContactMethod, string Address, DateOnly DeliverOn, string DeliverWindow, string? Note,
    string? ItemId = null, int? Qty = null, string? FullName = null);

/// <summary>29 Nov: everything the Gifts page reads in one call (team members: their own requests and every gift that went out, for the "recent gift" alert) [Proposed].</summary>
public sealed record GiftState(IReadOnlyList<GiftItem> Items, IReadOnlyList<StockMove> Moves, IReadOnlyList<Gift> Gifts, string AdminEmail);

/// <summary>One earlier gift to the same customer: when, what, why, and its id (the history page opens on it).</summary>
public sealed record GiftHistoryLine(string Id, DateTimeOffset At, GiftReason Reason, Bi ItemName, int Qty, GiftStatus Status, string? Why, string? RelatedRef, string RequestedBy);

/// <summary>Every gift to this customer, and the ones inside the alert window (given in the last six months). An alert, never a block.</summary>
public sealed record GiftHistory(IReadOnlyList<GiftHistoryLine> All, IReadOnlyList<GiftHistoryLine> Recent, int WindowMonths);

public sealed record GiftStock(GiftItem Item, int Available, bool Low);

/// <summary>
/// Gifts (owner, 23 Nov): CX sends a gift to a customer; the request is emailed to the Administration team, with a stock per item. Only CX
/// opens it. A team member asks, the CX manager approves or rejects, the member then fills the delivery details and sends.
/// </summary>
public sealed class GiftService(IGiftStore store, IGiftMailer mailer, IClock clock, IRulesSource? rules = null, ISettingsStore? settings = null)
{
    public const string AdminEmail = "administration@psi.sample";

    /// <summary>Where the requests are emailed: the setting gift_settings.adminEmail (CX manager), else the default.</summary>
    public async Task<string> AdminEmailAsync(CancellationToken ct = default)
    {
        var v = settings is null ? null : await settings.CurrentAsync(SettingKeys.GiftSettings, ct);
        return v?.Value is { ValueKind: System.Text.Json.JsonValueKind.Object } o && o.TryGetProperty("adminEmail", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String && e.GetString()!.Contains('@')
            ? e.GetString()!.Trim() : AdminEmail;
    }

    public async Task<ServiceResult<GiftState>> StateAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null || !ReadsInventory(actor)) return Deny<GiftState>(actor, CxOnly);
        // the two admins see the inventory: the sent and delivered gifts are there only because they take stock out
        var gifts = (await store.GiftsAsync(ct)).Where(g => actor.Role == RoleId.Cxmgr || (IsCx(actor) && g.RequestedById == actor.UserId) || g.Status is GiftStatus.Sent or GiftStatus.Delivered)
            .OrderByDescending(g => g.RequestedAt).ToList();
        return ServiceResult<GiftState>.Ok(new GiftState(await store.ItemsAsync(ct), await store.MovesAsync(ct), gifts, await AdminEmailAsync(ct)));
    }

    public async Task<ServiceResult<GiftItem>> UpdateItemAsync(Actor? actor, string id, Bi name, GiftKind kind, Bi nature, decimal? unitValue, int lowAt, bool archived, CancellationToken ct = default)
    {
        if (actor is null || !ManagesInventory(actor.Role)) return Deny<GiftItem>(actor, InventoryOnly);
        var item = (await store.ItemsAsync(ct)).FirstOrDefault(i => i.Id == id);
        if (item is null) return ServiceResult<GiftItem>.Fail(Failure.NotFound, "Gift item not found.");
        if (string.IsNullOrWhiteSpace(name.En) || string.IsNullOrWhiteSpace(name.Ar)) return ServiceResult<GiftItem>.Fail(Failure.Invalid, "A gift item has a name in English and Arabic.");
        if (lowAt < 0 || unitValue < 0) return ServiceResult<GiftItem>.Fail(Failure.Invalid, "Numbers cannot be negative.");
        var next = item with { Name = name, Kind = kind, Nature = nature, UnitValue = unitValue, LowAt = lowAt, Archived = archived };
        await store.UpdateItemAsync(next, ct);
        return ServiceResult<GiftItem>.Ok(next);
    }

    /// <summary>One time: the items, stock moves and gifts the Gifts page kept as a collection. CX manager, empty register only [Proposed].</summary>
    public async Task<ServiceResult<int>> ImportAsync(Actor? actor, IReadOnlyList<GiftItem> items, IReadOnlyList<StockMove> moves, IReadOnlyList<Gift> gifts, CancellationToken ct = default)
    {
        if (actor is null || !ManagesInventory(actor.Role)) return Deny<int>(actor, InventoryOnly);
        if ((await store.ItemsAsync(ct)).Count > 0 || (await store.GiftsAsync(ct)).Count > 0) return ServiceResult<int>.Fail(Failure.Conflict, "The gift register is already on the server.");
        await store.ImportAsync(items, moves, gifts, ct);
        return ServiceResult<int>.Ok(items.Count + moves.Count + gifts.Count);
    }

    private static ServiceResult<T> Deny<T>(Actor? a, string msg)
        => a is null ? ServiceResult<T>.Fail(Failure.Unauthenticated, "Sign in first.") : ServiceResult<T>.Fail(Failure.Forbidden, msg);

    private static bool IsCx(Actor a) => a.Role is RoleId.Cxmgr or RoleId.Cxteam;
    /// <summary>30 Nov (owner): the Super admin, the Admin and the CX manager set up the inventory: the items, what each is, and the stock.</summary>
    public static bool ManagesInventory(RoleId r) => r is RoleId.Cxmgr or RoleId.Admin or RoleId.Useradmin;
    private static bool ReadsInventory(Actor a) => IsCx(a) || ManagesInventory(a.Role);
    private const string InventoryOnly = "The Super admin, the Admin and the CX manager set up the gift inventory.";
    private const string CxOnly = "Gifts are for the CX manager and the CX team.";

    public async Task<ServiceResult<IReadOnlyList<GiftStock>>> StockAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null || !ReadsInventory(actor)) return Deny<IReadOnlyList<GiftStock>>(actor, CxOnly);
        var gifts = await store.GiftsAsync(ct);
        var moves = await store.MovesAsync(ct);
        var rows = (await store.ItemsAsync(ct)).Where(i => !i.Archived).Select(i =>
        {
            var left = Available(i.Id, moves, gifts);
            return new GiftStock(i, left, left <= i.LowAt);
        }).ToList();
        return ServiceResult<IReadOnlyList<GiftStock>>.Ok(rows);
    }

    /// <summary>Stock received minus every gift that was emailed (sent or delivered). A cancelled or unsent request takes nothing out.</summary>
    internal static int Available(string itemId, IEnumerable<StockMove> moves, IEnumerable<Gift> gifts)
        => moves.Where(m => m.ItemId == itemId).Sum(m => m.Qty)
           - gifts.Where(g => g.ItemId == itemId && g.Status is GiftStatus.Sent or GiftStatus.Delivered).Sum(g => g.Qty);

    public async Task<ServiceResult<IReadOnlyList<Gift>>> ListAsync(Actor? actor, GiftStatus? status, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<IReadOnlyList<Gift>>(actor, CxOnly);
        var all = (await store.GiftsAsync(ct)).Where(g => status is null || g.Status == status);
        // A team member sees their own requests; the CX manager sees all (the approvals queue).
        if (actor.Role == RoleId.Cxteam) all = all.Where(g => g.RequestedById == actor.UserId);
        return ServiceResult<IReadOnlyList<Gift>>.Ok(all.OrderByDescending(g => g.RequestedAt).ToList());
    }

    public async Task<ServiceResult<GiftItem>> AddItemAsync(Actor? actor, Bi name, GiftKind kind, Bi nature, decimal? unitValue, int lowAt, int openingStock, CancellationToken ct = default)
    {
        if (actor is null || !ManagesInventory(actor.Role)) return Deny<GiftItem>(actor, InventoryOnly);
        if (string.IsNullOrWhiteSpace(name.En) || string.IsNullOrWhiteSpace(name.Ar)) return ServiceResult<GiftItem>.Fail(Failure.Invalid, "A gift item has a name in English and Arabic.");
        if (lowAt < 0 || openingStock < 0 || unitValue < 0) return ServiceResult<GiftItem>.Fail(Failure.Invalid, "Numbers cannot be negative.");
        var item = await store.AddItemAsync(id => new GiftItem(id, name, kind, nature, unitValue, lowAt), ct);
        if (openingStock > 0) await store.AddMoveAsync(id => new StockMove(id, item.Id, openingStock, clock.UtcNow, actor.Email, "Opening stock"), ct);
        return ServiceResult<GiftItem>.Ok(item);
    }

    public async Task<ServiceResult<StockMove>> MoveStockAsync(Actor? actor, string itemId, int qty, string? note, CancellationToken ct = default)
    {
        if (actor is null || !ManagesInventory(actor.Role)) return Deny<StockMove>(actor, InventoryOnly);
        if (qty == 0) return ServiceResult<StockMove>.Fail(Failure.Invalid, "A stock movement is not zero.");
        var item = (await store.ItemsAsync(ct)).FirstOrDefault(i => i.Id == itemId);
        if (item is null) return ServiceResult<StockMove>.Fail(Failure.NotFound, "Gift item not found.");
        if (qty < 0)
        {
            var left = Available(itemId, await store.MovesAsync(ct), await store.GiftsAsync(ct));
            if (left + qty < 0) return ServiceResult<StockMove>.Fail(Failure.Invalid, "The stock cannot go below zero.");
        }
        return ServiceResult<StockMove>.Ok(await store.AddMoveAsync(id => new StockMove(id, itemId, qty, clock.UtcNow, actor.Email, note), ct));
    }

    /// <summary>A request. The CX manager's own is approved at once; a team member's waits for the manager and needs a justification.</summary>
    public async Task<ServiceResult<Gift>> RequestAsync(Actor? actor, NewGiftRequest r, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<Gift>(actor, CxOnly);
        if (string.IsNullOrWhiteSpace(r.FullName)) return ServiceResult<Gift>.Fail(Failure.Invalid, "A gift goes to a named customer.");
        if (r.Qty < 1) return ServiceResult<Gift>.Fail(Failure.Invalid, "At least one gift.");
        if (!string.IsNullOrEmpty(r.ItemId) && (await store.ItemsAsync(ct)).All(i => i.Id != r.ItemId || i.Archived)) return ServiceResult<Gift>.Fail(Failure.NotFound, "Gift item not found.");
        if (r.Id is not null && !System.Text.RegularExpressions.Regex.IsMatch(r.Id, "^[A-Za-z0-9-]{3,60}$")) return ServiceResult<Gift>.Fail(Failure.Invalid, "A gift id is letters, digits and dashes.");
        var manager = actor.Role == RoleId.Cxmgr;
        if (!manager && string.IsNullOrWhiteSpace(r.Justification)) return ServiceResult<Gift>.Fail(Failure.Invalid, "Say why this customer is eligible for a gift.");
        var now = clock.UtcNow;
        var to = await AdminEmailAsync(ct);
        Gift Build(string id) => new(
            id, r.PersonId, r.FullName.Trim(), "", null, ContactMethod.Call, "", null, "", r.ItemId ?? "", r.Qty, r.Reason, null, r.RelatedRef ?? id,
            actor.Email, actor.UserId, now, to, manager ? GiftStatus.Approved : GiftStatus.Pending,
            Justification: r.Justification?.Trim(), ApprovedBy: manager ? actor.Email : null, DecidedAt: manager ? now : null,
            CaseTitle: r.CaseTitle, CaseFacts: r.CaseFacts, TeamNote: r.TeamNote, Where: r.Where);
        if (r.Id is not null)
        {
            var exact = Build(r.Id);
            return await store.AddExactAsync(exact, ct) ? ServiceResult<Gift>.Ok(exact) : ServiceResult<Gift>.Fail(Failure.Conflict, "A gift with this id exists.");
        }
        return ServiceResult<Gift>.Ok(await store.AddAsync(Build, ct));
    }

    /// <summary>The CX manager approves or rejects a request that is waiting.</summary>
    public async Task<ServiceResult<Gift>> DecideAsync(Actor? actor, string id, bool approve, string? note, CancellationToken ct = default, string? itemId = null)
    {
        if (actor is null || actor.Role != RoleId.Cxmgr) return Deny<Gift>(actor, "The CX manager approves or rejects gifts.");
        var g = await store.GetAsync(id, ct);
        if (g is null) return ServiceResult<Gift>.Fail(Failure.NotFound, "Gift request not found.");
        if (g.Status != GiftStatus.Pending) return ServiceResult<Gift>.Fail(Failure.Conflict, "This request was already decided.");
        if (!approve && string.IsNullOrWhiteSpace(note)) return ServiceResult<Gift>.Fail(Failure.Invalid, "Say why it is not approved.");
        if (!string.IsNullOrEmpty(itemId) && (await store.ItemsAsync(ct)).All(i => i.Id != itemId || i.Archived)) return ServiceResult<Gift>.Fail(Failure.NotFound, "Gift item not found.");
        var next = g with { Status = approve ? GiftStatus.Approved : GiftStatus.Rejected, ApprovedBy = actor.Email, DecidedAt = clock.UtcNow, DecisionNote = note?.Trim(), ItemId = string.IsNullOrEmpty(itemId) ? g.ItemId : itemId };
        return await Replace(next, GiftStatus.Pending, ct);
    }

    /// <summary>The requester (or the manager) fills the delivery details and emails Administration. Takes the quantity out of the stock.</summary>
    public async Task<ServiceResult<Gift>> SendAsync(Actor? actor, string id, SendDetails d, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<Gift>(actor, CxOnly);
        var g = await store.GetAsync(id, ct);
        if (g is null) return ServiceResult<Gift>.Fail(Failure.NotFound, "Gift request not found.");
        if (actor.Role == RoleId.Cxteam && g.RequestedById != actor.UserId) return ServiceResult<Gift>.Fail(Failure.Forbidden, "Only the person who asked sends it.");
        if (g.Status != GiftStatus.Approved) return ServiceResult<Gift>.Fail(Failure.Conflict, "Only an approved request is sent.");
        if (string.IsNullOrWhiteSpace(d.Phone) || string.IsNullOrWhiteSpace(d.Address) || string.IsNullOrWhiteSpace(d.DeliverWindow))
            return ServiceResult<Gift>.Fail(Failure.Invalid, "Administration needs the phone, the address and the delivery window.");
        if (d.DeliverOn < DateOnly.FromDateTime(UaeTime.ToWall(clock.UtcNow))) return ServiceResult<Gift>.Fail(Failure.Invalid, "The delivery day cannot be in the past.");
        var itemId = string.IsNullOrEmpty(d.ItemId) ? g.ItemId : d.ItemId;
        var qty = d.Qty ?? g.Qty;
        if (qty < 1) return ServiceResult<Gift>.Fail(Failure.Invalid, "At least one gift.");
        var item = (await store.ItemsAsync(ct)).FirstOrDefault(i => i.Id == itemId && !i.Archived);
        if (item is null) return ServiceResult<Gift>.Fail(Failure.Invalid, "Choose the gift before sending.");
        var left = Available(itemId, await store.MovesAsync(ct), await store.GiftsAsync(ct));
        if (left < qty) return ServiceResult<Gift>.Fail(Failure.Invalid, $"Only {left} in stock.");
        var next = g with
        {
            Phone = d.Phone.Trim(), Email = d.Email, ContactMethod = d.ContactMethod, Address = d.Address.Trim(), DeliverOn = d.DeliverOn, DeliverWindow = d.DeliverWindow, Note = d.Note,
            Status = GiftStatus.Sent, ItemId = itemId, Qty = qty, FullName = string.IsNullOrWhiteSpace(d.FullName) ? g.FullName : d.FullName.Trim(), EmailedTo = await AdminEmailAsync(ct),
        };
        var saved = await Replace(next, GiftStatus.Approved, ct);
        if (saved.IsOk) await mailer.SendAsync(saved.Value!, item, g.EmailedTo, ct);
        return saved;
    }

    /// <summary>Administration confirms delivery. In the real platform this is the link in the email; here CX records it.</summary>
    public async Task<ServiceResult<Gift>> MarkDeliveredAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<Gift>(actor, CxOnly);
        var g = await store.GetAsync(id, ct);
        if (g is null) return ServiceResult<Gift>.Fail(Failure.NotFound, "Gift request not found.");
        if (g.Status != GiftStatus.Sent) return ServiceResult<Gift>.Fail(Failure.Conflict, "Only a sent gift is delivered.");
        return await Replace(g with { Status = GiftStatus.Delivered, DeliveredAt = clock.UtcNow }, GiftStatus.Sent, ct);
    }

    /// <summary>Cancels a request that has not been delivered; a sent one returns its quantity to the stock. The requester or the manager.</summary>
    public async Task<ServiceResult<Gift>> CancelAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<Gift>(actor, CxOnly);
        var g = await store.GetAsync(id, ct);
        if (g is null) return ServiceResult<Gift>.Fail(Failure.NotFound, "Gift request not found.");
        if (actor.Role == RoleId.Cxteam && g.RequestedById != actor.UserId) return ServiceResult<Gift>.Fail(Failure.Forbidden, "Only the person who asked cancels it.");
        if (g.Status is GiftStatus.Delivered or GiftStatus.Cancelled or GiftStatus.Rejected) return ServiceResult<Gift>.Fail(Failure.Conflict, "This request can no longer be cancelled.");
        return await Replace(g with { Status = GiftStatus.Cancelled, CancelledAt = clock.UtcNow }, g.Status, ct);
    }

    /// <summary>
    /// Owner, 26 Nov: a customer who got a gift in the alert window (6 months by default, a rule) is not blocked from another; CX is told when, and why, and can open the
    /// full history. The match is the person id, or the full name when the request has no person id.
    /// </summary>

    public async Task<ServiceResult<GiftHistory>> HistoryAsync(Actor? actor, string? personId, string? fullName, string? excludeId = null, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<GiftHistory>(actor, CxOnly);
        if (string.IsNullOrWhiteSpace(personId) && string.IsNullOrWhiteSpace(fullName)) return ServiceResult<GiftHistory>.Fail(Failure.Invalid, "Say which customer: a person id or a full name.");
        return ServiceResult<GiftHistory>.Ok(await BuildHistory(personId, fullName, excludeId, clock.UtcNow, ct));
    }

    /// <summary>The same history for a request waiting for approval: the other gifts to its customer, so the CX manager decides with the story.</summary>
    public async Task<ServiceResult<GiftHistory>> HistoryOfRequestAsync(Actor? actor, string giftId, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<GiftHistory>(actor, CxOnly);
        var g = await store.GetAsync(giftId, ct);
        if (g is null) return ServiceResult<GiftHistory>.Fail(Failure.NotFound, "Gift request not found.");
        if (actor.Role == RoleId.Cxteam && g.RequestedById != actor.UserId) return ServiceResult<GiftHistory>.Fail(Failure.Forbidden, "Only the person who asked reads this.");
        return ServiceResult<GiftHistory>.Ok(await BuildHistory(g.PersonId, g.FullName, g.Id, clock.UtcNow, ct));
    }

    private async Task<GiftHistory> BuildHistory(string? personId, string? fullName, string? excludeId, DateTimeOffset now, CancellationToken ct)
    {
        static string Norm(string? n) => string.Join(' ', (n ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        var items = (await store.ItemsAsync(ct)).ToDictionary(i => i.Id);
        var mine = (await store.GiftsAsync(ct))
            .Where(g => g.Id != excludeId && g.Status != GiftStatus.Cancelled && g.Status != GiftStatus.Rejected)
            .Where(g => !string.IsNullOrWhiteSpace(personId) && g.PersonId == personId || string.IsNullOrWhiteSpace(g.PersonId) && Norm(fullName) != "" && Norm(g.FullName) == Norm(fullName))
            .Select(g => new GiftHistoryLine(g.Id, GivenAt(g), g.Reason, items.TryGetValue(g.ItemId, out var it) ? it.Name : new Bi(g.ItemId, g.ItemId), g.Qty, g.Status,
                g.Justification ?? g.CaseTitle?.En ?? g.Note, g.RelatedRef, g.RequestedBy))
            .OrderByDescending(l => l.At).ToList();
        // the window is a rule the CX manager can change (Settings, Rules)
        var months = rules is null ? RulesBag.Default.GiftAlertMonths : (await rules.RulesAsync(ct)).GiftAlertMonths;
        var since = now.AddMonths(-months);
        return new GiftHistory(mine, mine.Where(l => l.Status is GiftStatus.Sent or GiftStatus.Delivered && l.At >= since).ToList(), months);
    }

    /// <summary>The date a gift counts from: delivery, else the delivery day it was sent for, else when it was asked.</summary>
    private static DateTimeOffset GivenAt(Gift g)
        => g.DeliveredAt ?? (g.DeliverOn is { } d ? UaeTime.ToUtc(d.ToDateTime(TimeOnly.MinValue)) : g.RequestedAt);

    /// <summary>Whether a recovery gift reached this person (emailed or delivered): the "gift" in how a detractor was reached.</summary>
    public async Task<bool> HasRecoveryGiftAsync(string personId, CancellationToken ct = default)
        => (await store.GiftsAsync(ct)).Any(g => g.PersonId == personId && g.Reason == GiftReason.Recovery && g.Status is GiftStatus.Sent or GiftStatus.Delivered);

    private async Task<ServiceResult<Gift>> Replace(Gift next, GiftStatus expected, CancellationToken ct)
        => await store.TryReplaceAsync(next, expected, ct)
            ? ServiceResult<Gift>.Ok(next)
            : ServiceResult<Gift>.Fail(Failure.Conflict, "Someone else changed this request first. Reload and try again.");
}
