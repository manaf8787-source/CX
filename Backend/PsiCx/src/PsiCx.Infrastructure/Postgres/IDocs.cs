namespace PsiCx.Infrastructure.Postgres;

/// <summary>One filter of <see cref="IDocs.PageAsync{T}"/>: a field of the stored JSON compared with a value.</summary>
public sealed record DocFilter(string Field, string Op, string Value, bool IsTime = false);

/// <summary>
/// The only thing the Postgres stores know about the database: a table of documents (id, group, JSON).
/// Every business table has this same shape, so adding a table is one line in <see cref="PgSchema"/>.
/// Two implementations: <see cref="PgDocs"/> (real) and an in-memory one used by the tests.
/// </summary>
public interface IDocs
{
    Task<T?> GetAsync<T>(string table, string id, CancellationToken ct = default);
    /// <summary>All documents in insertion order, or only one group.</summary>
    Task<IReadOnlyList<T>> ListAsync<T>(string table, string? group = null, CancellationToken ct = default);
    /// <summary>First document whose JSON field equals the value (email, token hash...).</summary>
    Task<T?> FindAsync<T>(string table, string field, string value, CancellationToken ct = default);
    /// <summary>False when the id (or any unique index) already exists; nothing is written then.</summary>
    Task<bool> InsertAsync<T>(string table, string id, T value, string group = "", CancellationToken ct = default);
    /// <summary>Inserts the new ones and returns how many were new; existing ids are left untouched.</summary>
    Task<int> InsertManyIfNewAsync<T>(string table, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default);
    /// <summary>Inserts or overwrites (insertion order of existing ones is kept).</summary>
    Task UpsertAsync<T>(string table, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default);
    /// <summary>Overwrites only when the stored JSON field still equals the expected text (two people at once).</summary>
    Task<bool> ReplaceIfAsync<T>(string table, string id, T value, string field, string expected, CancellationToken ct = default);
    /// <summary>Inserts only when the group has exactly this many documents (the next version of a setting).</summary>
    Task<bool> InsertIfGroupCountAsync<T>(string table, string id, string group, T value, int expectedCount, CancellationToken ct = default);
    Task DeleteAsync(string table, string id, CancellationToken ct = default);
    /// <summary>Deletes the group and writes the new items in one transaction.</summary>
    Task ReplaceGroupAsync<T>(string table, string group, IReadOnlyList<(string Id, T Value)> items, CancellationToken ct = default);
    /// <summary>Deletes groups between two values (inclusive, text order, ISO dates sort correctly) and writes the new items in one transaction.</summary>
    Task ReplaceRangeAsync<T>(string table, string fromGroup, string toGroup, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default);
    Task<(IReadOnlyList<T> Items, int Total)> PageAsync<T>(string table, IReadOnlyList<DocFilter> filters, bool newestFirst, int skip, int take, CancellationToken ct = default);
    /// <summary>1, 2, 3... per counter name, never repeated (ids such as ca-1).</summary>
    Task<long> NextAsync(string counter, CancellationToken ct = default);
    /// <summary>Raises a counter to at least this value (after an import with its own ids); never lowers it.</summary>
    Task BumpAsync(string counter, long atLeast, CancellationToken ct = default);
}
