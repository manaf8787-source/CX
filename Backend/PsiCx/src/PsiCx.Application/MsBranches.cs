using System.Text.Json;
using System.Text.RegularExpressions;
using PsiCx.Domain;

namespace PsiCx.Application;

/// <summary>A branch, gallery, office or call/WhatsApp line a mystery shopper visit can target. Wire: { id, envId, name: { en, ar }, kind, active }.</summary>
public sealed record MsBranch(string Id, string EnvId, Bi Name, string Kind, bool Active);

/// <summary>
/// 30 Nov (owner): the list of branches and galleries is kept in the portal by the CX manager (setting ms_branches), not read from the CRM.
/// Contract: React-Frontend/src/data/msBranches.ts. A branch is never deleted, only switched off, so past visits and cases keep their place.
/// Until the first save the code defaults apply; the default names are placeholders [Proposed] the CX manager replaces with the real list.
/// </summary>
public static class MsBranches
{
    public static readonly IReadOnlyList<string> Envs = ["dub", "auh", "ast", "ai"];
    public static readonly IReadOnlyList<string> Kinds = ["gallery", "branch", "office", "line"];
    /// <summary>The checklist channels visited in person: the branch is required for them.</summary>
    public static bool NeedsBranch(MsChannel c) => c is MsChannel.Branch or MsChannel.Viewing;

    private static Bi B(string en, string ar) => new(en, ar);

    /// <summary>Same list as DEFAULT_BRANCHES in the screen (sample names, [Proposed]).</summary>
    public static readonly IReadOnlyList<MsBranch> Defaults =
    [
        new("br-dub-marina", "dub", B("Dubai Marina gallery", "معرض دبي مارينا"), "gallery", true),
        new("br-dub-bb", "dub", B("Business Bay office", "مكتب الخليج التجاري"), "office", true),
        new("br-auh-reem", "auh", B("Al Reem Island gallery", "معرض جزيرة الريم"), "gallery", true),
        new("br-auh-yas", "auh", B("Yas Island gallery", "معرض جزيرة ياس"), "gallery", true),
        new("br-auh-hq", "auh", B("Abu Dhabi head office", "المكتب الرئيسي أبوظبي"), "branch", true),
        new("br-ast-leasing", "ast", B("PSI Assets leasing office", "مكتب التأجير PSI للأصول"), "office", true),
        new("br-ai-line", "ai", B("PSI-AI sales line", "خط مبيعات PSI-AI"), "line", true),
    ];

    public static string EnvName(string env) => env switch { "dub" => "Dubai", "auh" => "Abu Dhabi", "ast" => "PSI Assets", "ai" => "PSI-AI", _ => env };
    public static Bi EnvNameBi(string env) => env switch
    {
        "dub" => B("Dubai", "دبي"), "auh" => B("Abu Dhabi", "أبوظبي"), "ast" => B("PSI Assets", "PSI للأصول"), "ai" => B("PSI-AI", "PSI-AI"), _ => B(env, env),
    };

    private static string Str(JsonElement o, string n) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>Reads a saved value. Rows that are not objects are skipped here; the validator refuses them at save time.</summary>
    public static IReadOnlyList<MsBranch> Read(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Array } arr) return Defaults;
        var list = new List<MsBranch>();
        foreach (var r in arr.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) continue;
            var name = r.TryGetProperty("name", out var n) ? n : default;
            var active = !r.TryGetProperty("active", out var a) || a.ValueKind != JsonValueKind.False;
            list.Add(new MsBranch(Str(r, "id"), Str(r, "envId"), new Bi(Str(name, "en").Trim(), Str(name, "ar").Trim()), Str(r, "kind"), active));
        }
        return list;
    }

    public static async Task<IReadOnlyList<MsBranch>> CurrentAsync(ISettingsStore? settings, CancellationToken ct = default) =>
        settings is null ? Defaults : Read((await settings.CurrentAsync(SettingKeys.MsBranches, ct))?.Value);

    /// <summary>A branch by id, switched off ones included; a sample branch replaced by the first save is still found for the visits sent to it.</summary>
    public static MsBranch? Find(IReadOnlyList<MsBranch> list, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (list.FirstOrDefault(b => b.Id == id) is { } found) return found;
        return Defaults.FirstOrDefault(b => b.Id == id) is { } sample ? sample with { Active = false } : null;
    }

    private static string Key(Bi n) => (n.En.Length > 0 ? n.En : n.Ar).Trim().ToLowerInvariant();
    private static string Label(Bi n) => n.En.Length > 0 ? n.En : n.Ar;

    /// <summary>The save rules (spec section 3). Null when the value is fine.</summary>
    public static string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Array) return "The branches are a list.";
        var rows = new List<MsBranch>();
        foreach (var r in value.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) return "Every branch is an entry with its fields.";
            if (r.TryGetProperty("active", out var a) && a.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return "active is true or false.";
            rows.Add(Read(JsonSerializer.SerializeToElement(new[] { r }))[0]);
        }
        foreach (var b in rows)
        {
            if (!Regex.IsMatch(b.Id, "^[A-Za-z0-9-]{3,80}$")) return $"'{b.Id}': a branch id is 3 to 80 letters, digits or dashes.";
            if (b.Name.En.Length == 0 && b.Name.Ar.Length == 0) return $"{b.Id}: the branch needs a name.";
            if (!Envs.Contains(b.EnvId)) return $"{b.Id}: the environment is one of dub, auh, ast, ai.";
            if (!Kinds.Contains(b.Kind)) return $"{b.Id}: the kind is one of gallery, branch, office, line.";
        }
        if (rows.GroupBy(b => b.Id).FirstOrDefault(g => g.Count() > 1) is { } twice) return $"The id {twice.Key} appears twice.";
        if (rows.GroupBy(b => (b.EnvId, Key(b.Name))).FirstOrDefault(g => g.Count() > 1) is { } same)
            return $"Two branches in {EnvName(same.Key.EnvId)} have the same name ({Label(same.First().Name)}).";
        // a branch is never deleted, only switched off: compare with the previous saved version by id. The first save replaces the
        // sample defaults freely (they are placeholders); a visit sent to a sample branch before that still shows its name (Find falls back).
        if (previous is not { ValueKind: JsonValueKind.Array }) return null;
        var before = Read(previous);
        var ids = rows.Select(b => b.Id).ToHashSet();
        if (before.FirstOrDefault(b => !ids.Contains(b.Id)) is { } gone)
            return $"{Label(gone.Name)} was removed. A branch is never deleted, only switched off, so past visits and cases keep their place.";
        return null;
    }

    /// <summary>The audit line of a save: what was added and what was switched on or off (one line per save).</summary>
    public static Bi Diff(JsonElement? previous, JsonElement next, int version)
    {
        var before = Read(previous).ToDictionary(b => b.Id);
        var en = new List<string>();
        var ar = new List<string>();
        foreach (var b in Read(next))
        {
            if (!before.TryGetValue(b.Id, out var old))
            {
                en.Add($"branch added ({Label(b.Name)}, {EnvName(b.EnvId)})");
                ar.Add($"أُضيف فرع ({(b.Name.Ar.Length > 0 ? b.Name.Ar : b.Name.En)}، {EnvNameBi(b.EnvId).Ar})");
            }
            else if (old.Active != b.Active)
            {
                en.Add($"branch switched {(b.Active ? "on" : "off")} ({Label(b.Name)})");
                ar.Add($"{(b.Active ? "فُعّل" : "أُوقف")} فرع ({(b.Name.Ar.Length > 0 ? b.Name.Ar : b.Name.En)})");
            }
            else if (old.Name != b.Name || old.Kind != b.Kind)
            {
                en.Add($"branch changed ({Label(b.Name)})");
                ar.Add($"عُدّل فرع ({(b.Name.Ar.Length > 0 ? b.Name.Ar : b.Name.En)})");
            }
        }
        return en.Count == 0
            ? new Bi($"Mystery shopper: branches saved (version {version})", $"التسوق السري: حُفظت الفروع (النسخة {version})")
            : new Bi($"Mystery shopper: {string.Join("; ", en)}", $"التسوق السري: {string.Join("؛ ", ar)}");
    }
}

public sealed class MsBranchesValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.MsBranches;
    public string? Validate(JsonElement value, JsonElement? previous) => MsBranches.Validate(value, previous);
}
