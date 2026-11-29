using System.Data.Common;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PsiCx.Domain;

namespace PsiCx.Infrastructure.Postgres;

/// <summary>
/// <see cref="IDocs"/> over PostgreSQL. It only uses the standard ADO.NET types (DbDataSource); the Npgsql data source is created in one place (the API startup).
/// Values are sent as text and cast in SQL (::jsonb, ::timestamptz), so no driver-specific types are needed.
/// </summary>
public sealed partial class PgDocs(DbDataSource db) : IDocs
{
    private readonly JsonSerializerOptions _json = PsiJson.Create();

    [GeneratedRegex("^psi_[a-z_]+$")] private static partial Regex TableName();
    [GeneratedRegex("^[A-Za-z]+$")] private static partial Regex FieldName();

    private static string Tbl(string t) => TableName().IsMatch(t) ? t : throw new ArgumentException($"Bad table name: {t}");
    private static string Fld(string f) => FieldName().IsMatch(f) ? f : throw new ArgumentException($"Bad field name: {f}");

    private string Ser<T>(T v) => JsonSerializer.Serialize(v, _json);
    private T? De<T>(string s) => JsonSerializer.Deserialize<T>(s, _json);

    private static void Bind(DbCommand c, (string Name, object? Value)[] p)
    {
        foreach (var (n, v) in p)
        {
            var x = c.CreateParameter();
            x.ParameterName = n;
            x.Value = v ?? DBNull.Value;
            c.Parameters.Add(x);
        }
    }

    private async Task<List<string>> ReadAsync(string sql, CancellationToken ct, params (string, object?)[] p)
    {
        await using var cmd = db.CreateCommand(sql);
        Bind(cmd, p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<string>();
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    private async Task<int> RunAsync(string sql, CancellationToken ct, params (string, object?)[] p)
    {
        await using var cmd = db.CreateCommand(sql);
        Bind(cmd, p);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<T?> GetAsync<T>(string table, string id, CancellationToken ct = default)
    {
        var rows = await ReadAsync($"SELECT data::text FROM {Tbl(table)} WHERE id = @id", ct, ("id", id));
        return rows.Count == 0 ? default : De<T>(rows[0]);
    }

    public async Task<IReadOnlyList<T>> ListAsync<T>(string table, string? group = null, CancellationToken ct = default)
    {
        var rows = group is null
            ? await ReadAsync($"SELECT data::text FROM {Tbl(table)} ORDER BY seq", ct)
            : await ReadAsync($"SELECT data::text FROM {Tbl(table)} WHERE grp = @g ORDER BY seq", ct, ("g", group));
        return rows.Select(r => De<T>(r)!).ToList();
    }

    public async Task<T?> FindAsync<T>(string table, string field, string value, CancellationToken ct = default)
    {
        var rows = await ReadAsync($"SELECT data::text FROM {Tbl(table)} WHERE data->>'{Fld(field)}' = @v ORDER BY seq LIMIT 1", ct, ("v", value));
        return rows.Count == 0 ? default : De<T>(rows[0]);
    }

    public async Task<bool> InsertAsync<T>(string table, string id, T value, string group = "", CancellationToken ct = default)
        => await RunAsync($"INSERT INTO {Tbl(table)} (id, grp, data) VALUES (@id, @g, @d::jsonb) ON CONFLICT DO NOTHING", ct,
            ("id", id), ("g", group), ("d", Ser(value))) > 0;

    // One statement for the whole batch: unnest() turns three arrays into rows. Duplicated ids inside a batch: the last one wins.
    private (string[] Ids, string[] Groups, string[] Data) Arrays<T>(IReadOnlyList<(string Id, string Group, T Value)> items)
    {
        var last = new Dictionary<string, (string Group, string Data)>();
        foreach (var (id, g, v) in items) last[id] = (g, Ser(v));
        return (last.Keys.ToArray(), last.Values.Select(x => x.Group).ToArray(), last.Values.Select(x => x.Data).ToArray());
    }

    private const string FromArrays = "FROM unnest(@ids::text[], @gs::text[], @ds::text[]) AS x(id, grp, data)";

    public async Task<int> InsertManyIfNewAsync<T>(string table, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return 0;
        var (ids, gs, ds) = Arrays(items);
        return await RunAsync($"INSERT INTO {Tbl(table)} (id, grp, data) SELECT x.id, x.grp, x.data::jsonb {FromArrays} ON CONFLICT DO NOTHING", ct,
            ("ids", ids), ("gs", gs), ("ds", ds));
    }

    public async Task UpsertAsync<T>(string table, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return;
        var (ids, gs, ds) = Arrays(items);
        await RunAsync($"INSERT INTO {Tbl(table)} (id, grp, data) SELECT x.id, x.grp, x.data::jsonb {FromArrays} " +
                       "ON CONFLICT (id) DO UPDATE SET grp = EXCLUDED.grp, data = EXCLUDED.data, updated_at = now()", ct,
            ("ids", ids), ("gs", gs), ("ds", ds));
    }

    public async Task<bool> ReplaceIfAsync<T>(string table, string id, T value, string field, string expected, CancellationToken ct = default)
        => await RunAsync($"UPDATE {Tbl(table)} SET data = @d::jsonb, updated_at = now() WHERE id = @id AND data->>'{Fld(field)}' = @e", ct,
            ("d", Ser(value)), ("id", id), ("e", expected)) > 0;

    public async Task<bool> InsertIfGroupCountAsync<T>(string table, string id, string group, T value, int expectedCount, CancellationToken ct = default)
    {
        var t = Tbl(table);
        return await RunAsync($"INSERT INTO {t} (id, grp, data) SELECT @id, @g, @d::jsonb WHERE (SELECT count(*) FROM {t} WHERE grp = @g) = @n ON CONFLICT DO NOTHING", ct,
            ("id", id), ("g", group), ("d", Ser(value)), ("n", (long)expectedCount)) > 0;
    }

    public Task DeleteAsync(string table, string id, CancellationToken ct = default)
        => RunAsync($"DELETE FROM {Tbl(table)} WHERE id = @id", ct, ("id", id));

    public async Task ReplaceGroupAsync<T>(string table, string group, IReadOnlyList<(string Id, T Value)> items, CancellationToken ct = default)
    {
        var t = Tbl(table);
        if (items.Count == 0) { await RunAsync($"DELETE FROM {t} WHERE grp = @g", ct, ("g", group)); return; }
        var (ids, gs, ds) = Arrays(items.Select(i => (i.Id, group, i.Value)).ToList());
        // Two statements in one command are one transaction.
        await RunAsync($"DELETE FROM {t} WHERE grp = @g; INSERT INTO {t} (id, grp, data) SELECT x.id, x.grp, x.data::jsonb {FromArrays} ON CONFLICT (id) DO UPDATE SET grp = EXCLUDED.grp, data = EXCLUDED.data", ct,
            ("g", group), ("ids", ids), ("gs", gs), ("ds", ds));
    }

    public async Task ReplaceRangeAsync<T>(string table, string fromGroup, string toGroup, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default)
    {
        var t = Tbl(table);
        if (items.Count == 0) { await RunAsync($"DELETE FROM {t} WHERE grp >= @a AND grp <= @b", ct, ("a", fromGroup), ("b", toGroup)); return; }
        var (ids, gs, ds) = Arrays(items);
        await RunAsync($"DELETE FROM {t} WHERE grp >= @a AND grp <= @b; INSERT INTO {t} (id, grp, data) SELECT x.id, x.grp, x.data::jsonb {FromArrays} ON CONFLICT (id) DO UPDATE SET grp = EXCLUDED.grp, data = EXCLUDED.data", ct,
            ("a", fromGroup), ("b", toGroup), ("ids", ids), ("gs", gs), ("ds", ds));
    }

    public async Task<(IReadOnlyList<T> Items, int Total)> PageAsync<T>(string table, IReadOnlyList<DocFilter> filters, bool newestFirst, int skip, int take, CancellationToken ct = default)
    {
        var t = Tbl(table);
        var where = new StringBuilder();
        var p = new List<(string, object?)>();
        for (var i = 0; i < filters.Count; i++)
        {
            var f = filters[i];
            if (f.Op is not ("=" or ">=" or "<=")) throw new ArgumentException($"Bad operator: {f.Op}");
            where.Append(where.Length == 0 ? " WHERE " : " AND ");
            where.Append(f.IsTime ? $"(data->>'{Fld(f.Field)}')::timestamptz {f.Op} @v{i}::timestamptz" : $"data->>'{Fld(f.Field)}' {f.Op} @v{i}");
            p.Add(($"v{i}", f.Value));
        }
        var total = (await ReadAsync($"SELECT count(*)::text FROM {t}{where}", ct, p.ToArray()))[0];
        p.Add(("skip", (long)Math.Max(0, skip)));
        p.Add(("take", (long)Math.Max(0, take)));
        var rows = await ReadAsync($"SELECT data::text FROM {t}{where} ORDER BY seq {(newestFirst ? "DESC" : "ASC")} OFFSET @skip LIMIT @take", ct, p.ToArray());
        return (rows.Select(r => De<T>(r)!).ToList(), int.Parse(total));
    }

    public Task BumpAsync(string counter, long atLeast, CancellationToken ct = default)
        => RunAsync("INSERT INTO psi_counters (name, value) VALUES (@n, @v) ON CONFLICT (name) DO UPDATE SET value = GREATEST(psi_counters.value, EXCLUDED.value)", ct, ("n", counter), ("v", atLeast));

    public async Task<long> NextAsync(string counter, CancellationToken ct = default)
    {
        var rows = await ReadAsync("INSERT INTO psi_counters (name, value) VALUES (@n, 1) ON CONFLICT (name) DO UPDATE SET value = psi_counters.value + 1 RETURNING value::text", ct, ("n", counter));
        return long.Parse(rows[0]);
    }
}
