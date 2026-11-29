using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

/// <summary>What runs after a sync, an upload or a rule change: SLA results and personas are stored so the page reads, not computes.</summary>
public sealed class HrEngine(IHrStore store, IHrConfigSource config, IRulesSource rules, IClock clock)
{
    /// <summary>Evaluates one rule, or every active rule, against all events. A rule change re-evaluates all records of that rule; history follows the current rule.</summary>
    public async Task<int> ReevaluateAsync(string? ruleId = null, CancellationToken ct = default)
    {
        var cal = (await rules.RulesAsync(ct)).Calendar;
        var events = await store.EventsAsync(ct);
        var now = clock.UtcNow;
        var n = 0;
        foreach (var r in (await store.RulesAsync(ct)).Where(r => r.Active && (ruleId is null || r.Id == ruleId)))
        {
            await store.ReplaceResultsAsync(r.Id, HrSla.Evaluate(r, events, now, cal), ct);
            n++;
        }
        return n;
    }

    public async Task<int> RecomputePersonasAsync(CancellationToken ct = default)
    {
        var cfg = await config.CurrentAsync(ct);
        var kpis = (await store.KpisAsync(ct)).ToDictionary(k => k.Id);
        var scores = (await store.ScoresAsync(ct)).ToLookup(s => s.EmployeeRef);
        var targets = (await store.SkillTargetsAsync(ct)).ToLookup(t => t.JobId);
        var have = (await store.EmployeeSkillsAsync(ct)).ToLookup(s => s.EmployeeRef);
        var now = clock.UtcNow;
        var rows = new List<HrPersonaRow>();
        foreach (var e in (await store.EmployeesAsync(ct)).Where(e => e.Active))
        {
            var (results, trend) = HrPersonas.Signals(scores[e.Ref].Where(s => kpis.TryGetValue(s.KpiId, out var k) && k.JobId == e.JobId).Select(s => (s.Period, kpis[s.KpiId].Type, s.Score)));
            var levels = have[e.Ref].ToDictionary(s => s.SkillId, s => s.Level);
            var skills = HrPersonas.SkillsSignal(targets[e.JobId].Select(t => (levels.GetValueOrDefault(t.SkillId), t.Level)));
            var p = HrPersonas.Classify(results, skills, trend, cfg.Thresholds);
            rows.Add(new HrPersonaRow(e.Ref, p.PersonaId, results, skills, trend, now));
        }
        await store.ReplacePersonasAsync(rows, ct);
        return rows.Count;
    }

    /// <summary>The score the portal keeps: computed from the actual and the KPI target when there is one, otherwise the one Odoo gave (capped at 120).</summary>
    public static decimal ScoreOf(HrKpi kpi, decimal actual, decimal? given) =>
        HrKpiScoring.Score(actual, kpi.Target, kpi.HigherIsBetter) ?? Math.Min(given ?? 0m, HrKpiScoring.Cap);

    /// <summary>The employee's environment on a day: before a move it is the one the move left, after it the one it reached.</summary>
    public static EnvId EnvAt(HrEmployee e, IEnumerable<HrEnvMove> moves, DateOnly day)
    {
        var mine = moves.Where(m => m.EmployeeRef == e.Ref).OrderBy(m => m.On).ToList();
        if (mine.Count == 0) return e.EnvId;
        var last = mine.LastOrDefault(m => m.On <= day);
        return last?.To ?? mine[0].From;
    }
}

/// <summary>Reads the first sheet of an .xlsx (shared strings, inline strings and numbers) or a CSV into rows of text. No other package is needed.</summary>
public static class KpiSheetReader
{
    public const int MaxRows = 20_000;

    public static IReadOnlyList<string[]> Read(string fileName, byte[] bytes)
    {
        var name = fileName.ToLowerInvariant();
        if (name.EndsWith(".xlsx")) return Xlsx(bytes);
        if (name.EndsWith(".csv")) return Csv(Encoding.UTF8.GetString(bytes));
        throw new FormatException("Upload an Excel (.xlsx) or CSV file.");
    }

    private static IReadOnlyList<string[]> Csv(string text)
    {
        var rows = new List<string[]>();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = new List<string>(); var sb = new StringBuilder(); var q = false;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (q) { if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else if (c == '"') q = false; else sb.Append(c); }
                else if (c == '"') q = true;
                else if (c == ',') { cells.Add(sb.ToString().Trim()); sb.Clear(); }
                else sb.Append(c);
            }
            cells.Add(sb.ToString().Trim());
            rows.Add([.. cells]);
            if (rows.Count > MaxRows) throw new FormatException($"A file has at most {MaxRows} rows.");
        }
        return rows;
    }

    private static IReadOnlyList<string[]> Xlsx(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var shared = new List<string>();
        var ss = zip.GetEntry("xl/sharedStrings.xml");
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        if (ss is not null)
            foreach (var si in XDocument.Load(ss.Open()).Descendants(ns + "si")) shared.Add(string.Concat(si.Descendants(ns + "t").Select(t => t.Value)));
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml") ?? zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet") && e.FullName.EndsWith(".xml")).OrderBy(e => e.FullName).FirstOrDefault()
            ?? throw new FormatException("The workbook has no sheet.");
        var rows = new List<string[]>();
        foreach (var row in XDocument.Load(sheet.Open()).Descendants(ns + "row"))
        {
            var cells = new Dictionary<int, string>();
            foreach (var c in row.Elements(ns + "c"))
            {
                var col = ColumnIndex((string?)c.Attribute("r") ?? "A1");
                var t = (string?)c.Attribute("t");
                var v = c.Element(ns + "v")?.Value;
                var text = t switch
                {
                    "s" when int.TryParse(v, out var ix) && ix < shared.Count => shared[ix],
                    "inlineStr" => string.Concat(c.Descendants(ns + "t").Select(x => x.Value)),
                    _ => v ?? "",
                };
                cells[col] = text.Trim();
            }
            if (cells.Count == 0) continue;
            var arr = new string[cells.Keys.Max() + 1];
            for (var i = 0; i < arr.Length; i++) arr[i] = cells.GetValueOrDefault(i, "");
            rows.Add(arr);
            if (rows.Count > MaxRows) throw new FormatException($"A file has at most {MaxRows} rows.");
        }
        return rows;
    }

    private static int ColumnIndex(string reference)
    {
        var n = 0;
        foreach (var ch in reference.TakeWhile(char.IsLetter)) n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return Math.Max(0, n - 1);
    }

    public static bool TryNumber(string s, out decimal v) => decimal.TryParse(s, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out v);
}
