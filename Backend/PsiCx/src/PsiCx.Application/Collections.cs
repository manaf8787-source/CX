using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

/// <summary>One collection as stored: its value in the screens' own shape, a version that goes up on every save, who saved it.</summary>
public sealed record CollectionDoc(string Name, JsonElement Value, long Version, DateTimeOffset SavedAt, string SavedBy);

public interface ICollectionStore
{
    Task<IReadOnlyList<CollectionDoc>> AllAsync(CancellationToken ct = default);
    Task<CollectionDoc?> GetAsync(string name, CancellationToken ct = default);
    /// <summary>Writes when the stored version still equals <paramref name="expectedVersion"/> (0: not saved yet). False when someone saved in between.</summary>
    Task<bool> TrySaveAsync(CollectionDoc next, long expectedVersion, CancellationToken ct = default);
}

/// <summary>Reads and saves the portal's collections (see <see cref="CollectionAccess"/>). Nothing is filled in: an empty database is empty.</summary>
public sealed class CollectionService(ICollectionStore store, AuditService audit, IClock clock)
{
    /// <summary>8 MiB per collection: the interaction history is the largest and stays far below.</summary>
    public const int MaxJsonBytes = 8 * 1024 * 1024;

    /// <summary>Every collection this person may read that has been saved at least once.</summary>
    public async Task<ServiceResult<IReadOnlyList<CollectionDoc>>> AllAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<IReadOnlyList<CollectionDoc>>.Fail(Failure.Unauthenticated, "Sign in first.");
        var all = await store.AllAsync(ct);
        return ServiceResult<IReadOnlyList<CollectionDoc>>.Ok(all.Where(d => CollectionAccess.CanRead(d.Name, actor.Role)).OrderBy(d => d.Name, StringComparer.Ordinal).ToList());
    }

    public async Task<ServiceResult<CollectionDoc>> GetAsync(Actor? actor, string name, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<CollectionDoc>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CollectionAccess.IsKnown(name)) return ServiceResult<CollectionDoc>.Fail(Failure.NotFound, $"Unknown collection '{name}'.");
        if (!CollectionAccess.CanRead(name, actor.Role)) return ServiceResult<CollectionDoc>.Fail(Failure.Forbidden, "This role cannot read this data.");
        var doc = await store.GetAsync(name, ct);
        return doc is null ? ServiceResult<CollectionDoc>.Fail(Failure.NotFound, $"Collection '{name}' is empty.") : ServiceResult<CollectionDoc>.Ok(doc);
    }

    /// <summary>Saves the whole collection. A stale save (someone saved after you read it) is refused, never merged.</summary>
    public async Task<ServiceResult<CollectionDoc>> SaveAsync(Actor? actor, string name, JsonElement value, long expectedVersion, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<CollectionDoc>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CollectionAccess.IsKnown(name)) return ServiceResult<CollectionDoc>.Fail(Failure.NotFound, $"Unknown collection '{name}'.");
        if (!CollectionAccess.CanWrite(name, actor.Role)) return ServiceResult<CollectionDoc>.Fail(Failure.Forbidden, "This role cannot change this data.");
        if (value.ValueKind is JsonValueKind.Undefined) return ServiceResult<CollectionDoc>.Fail(Failure.Invalid, "A value is needed.");
        if (value.GetRawText().Length > MaxJsonBytes) return ServiceResult<CollectionDoc>.Fail(Failure.Invalid, "The value is too large.");

        var current = await store.GetAsync(name, ct);
        var currentVersion = current?.Version ?? 0;
        if (expectedVersion != currentVersion)
            return ServiceResult<CollectionDoc>.Fail(Failure.Conflict, $"Someone saved '{name}' since you loaded it (version {currentVersion}, you had {expectedVersion}). Reload and do it again.");

        var next = new CollectionDoc(name, value.Clone(), currentVersion + 1, clock.UtcNow, actor.UserId);
        if (!await store.TrySaveAsync(next, currentVersion, ct))
            return ServiceResult<CollectionDoc>.Fail(Failure.Conflict, "Someone saved at the same moment. Reload and do it again.");

        await audit.RecordAsync(actor, AuditKind.Action, new Bi($"Saved {name} (version {next.Version})", $"حفظ {name} (النسخة {next.Version})"), $"/collections/{name}", ct);
        return ServiceResult<CollectionDoc>.Ok(next);
    }
}
