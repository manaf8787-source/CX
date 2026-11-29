using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace PsiCx.Tests;

/// <summary>
/// 29 Nov: the list of every endpoint, kept in contract/routes.txt. The portal's own test (src/api/routes.contract.test.ts) reads the
/// same file and fails when a screen calls an endpoint that is not in it. When an endpoint is added, renamed or removed this test fails
/// and writes contract/routes.actual.txt: check the change, then copy that file over routes.txt.
/// </summary>
public class ApiContractTests
{
    /// <summary>"GET /api/v1/gifts/{}/send": the method, then the path with every {parameter} written as {}.</summary>
    public static List<string> Routes(Assembly api)
    {
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var controller in api.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var prefixes = controller.GetCustomAttributes<RouteAttribute>(true).Select(r => r.Template).DefaultIfEmpty("").ToList();
            foreach (var method in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                foreach (var http in method.GetCustomAttributes<HttpMethodAttribute>(true))
                    foreach (var prefix in prefixes)
                        foreach (var verb in http.HttpMethods)
                            lines.Add($"{verb} {Normalize(prefix, http.Template)}");
        }
        return [.. lines];
    }

    public static string Normalize(string prefix, string? template)
    {
        var path = string.IsNullOrEmpty(template) ? prefix : template.StartsWith('/') || template.StartsWith("~/") ? template.TrimStart('~') : $"{prefix}/{template}";
        path = "/" + path.Trim('/');
        return System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]*\}", "{}");
    }

    /// <summary>The folder that holds PsiCx.sln (contract/ sits beside it).</summary>
    public static string RepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PsiCx.sln"))) dir = dir.Parent;
            if (dir is not null) return dir.FullName;
        }
        throw new InvalidOperationException("PsiCx.sln not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Route_list_matches_contract_file()
    {
        var actual = Routes(typeof(Program).Assembly);
        var file = Path.Combine(RepoRoot(), "contract", "routes.txt");
        var expected = File.Exists(file) ? File.ReadAllLines(file).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList() : [];
        var added = actual.Except(expected).ToList();
        var removed = expected.Except(actual).ToList();
        if (added.Count + removed.Count > 0)
        {
            File.WriteAllLines(Path.Combine(RepoRoot(), "contract", "routes.actual.txt"), Header.Concat(actual));
            Assert.True(false, $"contract/routes.txt is out of date. New: {string.Join("; ", added)}. Gone: {string.Join("; ", removed)}. " +
                        "Check the portal still calls only what exists, then copy contract/routes.actual.txt over routes.txt.");
        }
    }

    [Fact]
    public void Every_route_is_under_api_v1_and_unique_per_method()
    {
        var routes = Routes(typeof(Program).Assembly);
        Assert.All(routes, r => Assert.StartsWith("/api/v1/", r.Split(' ')[1]));
        Assert.Equal(routes.Count, routes.Distinct().Count());
    }

    [Fact]
    public void Normalize_writes_parameters_as_braces()
    {
        Assert.Equal("/api/v1/gifts/{}/send", Normalize("api/v1/gifts", "{id}/send"));
        Assert.Equal("/api/v1/gifts", Normalize("api/v1/gifts", null));
        Assert.Equal("/api/v1/ms/cases/{}/actions/{}/done", Normalize("api/v1/ms/cases", "{id}/actions/{n:int}/done"));
    }

    public static readonly string[] Header =
    [
        "# Every endpoint of the PsiCx API: method and path, {} for a parameter. Written by ApiContractTests; read by the portal's",
        "# src/api/routes.contract.test.ts. Do not edit by hand: run the backend tests and copy contract/routes.actual.txt here.",
    ];
}
