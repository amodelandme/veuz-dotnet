using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal static class RoslynMcp
{
    public const string Path = "/api/mcp/roslyn";

    public static void MapRoslynMcp(this WebApplication app)
    {
        app.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments(Path))
            {
                var services = http.RequestServices;
                var repo = services.GetRequiredService<TargetRepoContext>().Current;
                if (repo is null || http.Request.Path != $"{Path}/{repo.OpenId}"
                    || http.Request.Headers.ContainsKey("Origin")
                    || !await services.GetRequiredService<IRoslynAnalyzer>().HasProjectsAsync(repo, http.RequestAborted))
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                // Keep this call pinned to the checked repo even if the picker switches mid-request.
                http.Items[typeof(TargetRepo)] = repo;
            }
            await next(http);
        });
        app.MapMcp($"{Path}/{{openId:guid}}");
    }
}

internal sealed class RoslynTools(IRoslynAnalyzer analyzer, IHttpContextAccessor accessor,
    SessionJsonSidecarStore<BoundaryRule[]> store)
{
    private TargetRepo Repo => accessor.HttpContext?.Items[typeof(TargetRepo)] as TargetRepo
        ?? throw new McpException("No active C# Target Repo.");

    [McpServerTool(Name = "boundary_violations", UseStructuredContent = true, ReadOnly = true)]
    [Description("Check saved architecture rules. Optionally supply temporary forbidden references with id, kind (project or namespace), from and to.")]
    public async Task<BoundaryResult> BoundaryViolations(IReadOnlyList<ForbiddenReference>? rules = null, CancellationToken ct = default)
    {
        if (rules is { Count: 0 } || rules?.Any(r => r is null || string.IsNullOrWhiteSpace(r.Id)
            || string.IsNullOrWhiteSpace(r.From) || string.IsNullOrWhiteSpace(r.To) || r.Kind is not ("project" or "namespace")) == true)
            throw new McpException("Specify id, kind (project or namespace), from and to for every rule.");
        var active = rules?.Select(r => new BoundaryRule(r.Id, r.Kind, r.From, r.To, "forbid")).ToArray()
            ?? await store.ReadAsync(Repo, saved => saved ?? [], ct);
        var analysis = await AnalyzeAsync(active, ct);
        var violations = analysis.Findings.Where(f => f.Category == FindingCategory.Architecture)
            .Select(f => new BoundaryViolation(f.Code, f.Message, f.SourceLocation)).ToList();
        foreach (var dependency in analysis.ProjectDependencies)
        {
            foreach (var rule in active.Where(r => r.Scope == "project" && r.Action == "forbid"
                && r.From == dependency.From && r.To == dependency.To))
                violations.Add(new(rule.Id, dependency.To, dependency.SourceLocation));
        }
        return new(violations);
    }

    [McpServerTool(Name = "call_graph", UseStructuredContent = true, ReadOnly = true)]
    [Description("Get direct calls and distinct caller/callee counts by C# method name, symbol ID or full signature such as App.Caller.Run().")]
    public async Task<CallGraphResult> CallGraph(string symbol, CancellationToken ct = default)
    {
        var symbols = (await AnalyzeAsync([], ct)).Symbols ?? throw new McpException("No call graph available.");
        var incoming = new List<CallEdge>();
        var outgoing = new List<CallEdge>();
        foreach (var (id, node) in symbols)
        {
            ct.ThrowIfCancellationRequested();
            var name = node.Label.Split('(')[0].Split('.').Last().Split('<')[0];
            if (symbol != id && symbol != node.Label && symbol != name) continue;
            foreach (var edge in node.Incoming)
                incoming.Add(new(symbols[edge.Id].Label, node.Label, symbols[edge.Id].SourceLocation));
            foreach (var edge in node.Outgoing)
                outgoing.Add(new(node.Label, symbols[edge.Id].Label, node.SourceLocation));
        }
        return new(incoming, outgoing);
    }

    [McpServerTool(Name = "diagnostics", UseStructuredContent = true, ReadOnly = true)]
    [Description("Report compiler and analyzer diagnostics on changed C# lines and new files.")]
    public async Task<DiagnosticsResult> Diagnostics(CancellationToken ct = default) =>
        new((await AnalyzeAsync([], ct)).Findings);

    [McpServerTool(Name = "unused_symbols", UseStructuredContent = true, ReadOnly = true)]
    [Description("Find dead and unused C# symbols in the current diff.")]
    public async Task<DiagnosticsResult> UnusedSymbols(CancellationToken ct = default) =>
        new((await AnalyzeAsync([], ct)).Findings.Where(f => f.Category == FindingCategory.Unused).ToArray());

    private async Task<AnalysisUpdate> AnalyzeAsync(BoundaryRule[] rules, CancellationToken ct) =>
        await analyzer.AnalyzeAsync(Repo, rules, ct) ?? throw new McpException("No C# projects found.");
}

internal sealed record DiagnosticsResult(IReadOnlyList<Finding> Findings);
internal sealed record ForbiddenReference(string Id, string Kind, string From, string To);
internal sealed record BoundaryViolation(string RuleId, string Message, string SourceLocation);
internal sealed record BoundaryResult(IReadOnlyList<BoundaryViolation> Violations);
internal sealed record CallEdge(string Caller, string Callee, string? SourceLocation);
internal sealed record CallGraphResult(IReadOnlyList<CallEdge> Incoming, IReadOnlyList<CallEdge> Outgoing)
{
    public int IncomingCoupling => Incoming.Select(e => e.Caller).Distinct().Count();
    public int OutgoingCoupling => Outgoing.Select(e => e.Callee).Distinct().Count();
}
