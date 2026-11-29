using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Infrastructure.Postgres;

namespace PsiCx.Tests;

/// <summary>
/// A second implementation of <see cref="IDocs"/> that keeps the JSON text in memory. The Postgres stores run on it in the tests,
/// so every record really goes through the same JSON writer and reader that goes to the database.
/// (The SQL of the real PgDocs is checked separately against a PostgreSQL server.)
/// </summary>
public sealed class MemoryDocs : IDocs
{
    private sealed record Row(string Id, string Group, long Seq, string Json);
    private readonly Dictionary<string, List<Row>> _t = [];
    private readonly Dictionary<string, long> _counters = [];
    private long _seq;
    private readonly object _gate = new();
    private readonly JsonSerializerOptions _o = PsiJson.Create();

    private List<Row> Table(string name) => _t.TryGetValue(name, out var l) ? l : _t[name] = [];
    private string Ser<T>(T v) => JsonSerializer.Serialize(v, _o);
    private T? De<T>(string s) => JsonSerializer.Deserialize<T>(s, _o);
    private static string? Field(string json, string f)
    {
        using var d = JsonDocument.Parse(json);
        if (!d.RootElement.TryGetProperty(f, out var e) || e.ValueKind == JsonValueKind.Null) return null;
        return e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString();
    }

    public Task<T?> GetAsync<T>(string table, string id, CancellationToken ct = default)
    { lock (_gate) { var r = Table(table).FirstOrDefault(x => x.Id == id); return Task.FromResult(r is null ? default : De<T>(r.Json)); } }

    public Task<IReadOnlyList<T>> ListAsync<T>(string table, string? group = null, CancellationToken ct = default)
    { lock (_gate) return Task.FromResult<IReadOnlyList<T>>(Table(table).Where(x => group is null || x.Group == group).OrderBy(x => x.Seq).Select(x => De<T>(x.Json)!).ToList()); }

    public Task<T?> FindAsync<T>(string table, string field, string value, CancellationToken ct = default)
    { lock (_gate) { var r = Table(table).OrderBy(x => x.Seq).FirstOrDefault(x => Field(x.Json, field) == value); return Task.FromResult(r is null ? default : De<T>(r.Json)); } }

    private bool UniqueClash(string table, string id, string group, string json)
    {
        var rows = Table(table);
        if (rows.Any(x => x.Id == id)) return true;
        // the same unique indexes as the database
        if (table == "psi_users" && Field(json, "email") is { } e && rows.Any(x => Field(x.Json, "email") == e)) return true;
        if (table is "psi_call_surveys" or "psi_ai_events" && rows.Any(x => x.Group == group)) return true;
        return false;
    }

    public Task<bool> InsertAsync<T>(string table, string id, T value, string group = "", CancellationToken ct = default)
    {
        lock (_gate)
        {
            var json = Ser(value);
            if (UniqueClash(table, id, group, json)) return Task.FromResult(false);
            Table(table).Add(new Row(id, group, ++_seq, json));
            return Task.FromResult(true);
        }
    }

    public Task<int> InsertManyIfNewAsync<T>(string table, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var n = 0;
            foreach (var (id, g, v) in items)
            {
                var json = Ser(v);
                if (UniqueClash(table, id, g, json)) continue;
                Table(table).Add(new Row(id, g, ++_seq, json)); n++;
            }
            return Task.FromResult(n);
        }
    }

    public Task UpsertAsync<T>(string table, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default)
    {
        lock (_gate)
            foreach (var (id, g, v) in items)
            {
                var rows = Table(table); var i = rows.FindIndex(x => x.Id == id);
                if (i >= 0) rows[i] = rows[i] with { Group = g, Json = Ser(v) }; else rows.Add(new Row(id, g, ++_seq, Ser(v)));
            }
        return Task.CompletedTask;
    }

    public Task<bool> ReplaceIfAsync<T>(string table, string id, T value, string field, string expected, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var rows = Table(table); var i = rows.FindIndex(x => x.Id == id && Field(x.Json, field) == expected);
            if (i < 0) return Task.FromResult(false);
            rows[i] = rows[i] with { Json = Ser(value) };
            return Task.FromResult(true);
        }
    }

    public Task<bool> InsertIfGroupCountAsync<T>(string table, string id, string group, T value, int expectedCount, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var rows = Table(table);
            if (rows.Count(x => x.Group == group) != expectedCount || rows.Any(x => x.Id == id)) return Task.FromResult(false);
            rows.Add(new Row(id, group, ++_seq, Ser(value)));
            return Task.FromResult(true);
        }
    }

    public Task DeleteAsync(string table, string id, CancellationToken ct = default) { lock (_gate) Table(table).RemoveAll(x => x.Id == id); return Task.CompletedTask; }

    public Task ReplaceGroupAsync<T>(string table, string group, IReadOnlyList<(string Id, T Value)> items, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Table(table).RemoveAll(x => x.Group == group);
            foreach (var (id, v) in items) { Table(table).RemoveAll(x => x.Id == id); Table(table).Add(new Row(id, group, ++_seq, Ser(v))); }
        }
        return Task.CompletedTask;
    }

    public Task ReplaceRangeAsync<T>(string table, string fromGroup, string toGroup, IReadOnlyList<(string Id, string Group, T Value)> items, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Table(table).RemoveAll(x => string.CompareOrdinal(x.Group, fromGroup) >= 0 && string.CompareOrdinal(x.Group, toGroup) <= 0);
            foreach (var (id, g, v) in items) { Table(table).RemoveAll(x => x.Id == id); Table(table).Add(new Row(id, g, ++_seq, Ser(v))); }
        }
        return Task.CompletedTask;
    }

    public Task<(IReadOnlyList<T> Items, int Total)> PageAsync<T>(string table, IReadOnlyList<DocFilter> filters, bool newestFirst, int skip, int take, CancellationToken ct = default)
    {
        lock (_gate)
        {
            bool Match(Row r) => filters.All(f =>
            {
                var v = Field(r.Json, f.Field);
                if (v is null) return false;
                var c = f.IsTime ? DateTimeOffset.Parse(v).CompareTo(DateTimeOffset.Parse(f.Value)) : string.CompareOrdinal(v, f.Value);
                return f.Op switch { "=" => c == 0, ">=" => c >= 0, "<=" => c <= 0, _ => false };
            });
            var found = Table(table).Where(Match).OrderBy(x => x.Seq).ToList();
            if (newestFirst) found.Reverse();
            return Task.FromResult<(IReadOnlyList<T>, int)>((found.Skip(skip).Take(take).Select(x => De<T>(x.Json)!).ToList(), found.Count));
        }
    }

    public Task BumpAsync(string counter, long atLeast, CancellationToken ct = default)
    { lock (_gate) { _counters[counter] = Math.Max(_counters.GetValueOrDefault(counter), atLeast); return Task.CompletedTask; } }

    public Task<long> NextAsync(string counter, CancellationToken ct = default)
    { lock (_gate) return Task.FromResult(_counters[counter] = _counters.GetValueOrDefault(counter) + 1); }
}
