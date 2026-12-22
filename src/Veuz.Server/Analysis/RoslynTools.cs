using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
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

internal sealed class RoslynTools(IRoslynAnalyzer analyzer, IHttpContextAccessor accessor)
{
    private TargetRepo Repo => accessor.HttpContext?.Items[typeof(TargetRepo)] as TargetRepo
        ?? throw new McpException("No active C# Target Repo.");

    [McpServerTool(Name = "boundary_violations", UseStructuredContent = true, ReadOnly = true)]
    [Description("Check forbidden C# references. Each rule has id, kind ('project' or 'namespace'), from and to. Use project names or namespace prefixes including descendants.")]
    public Task<BoundaryResult> BoundaryViolations(IReadOnlyList<BoundaryRule> rules, CancellationToken ct = default)
    {
        if (rules is not { Count: > 0 } || rules.Any(r => r is null || string.IsNullOrWhiteSpace(r.Id)
            || string.IsNullOrWhiteSpace(r.From) || string.IsNullOrWhiteSpace(r.To) || !Enum.IsDefined(r.Kind)))
            throw new McpException("Specify id, kind (project or namespace), from and to for every rule.");
        return analyzer.CheckBoundariesAsync(Repo, rules, ct);
    }

    [McpServerTool(Name = "call_graph", UseStructuredContent = true, ReadOnly = true)]
    [Description("Get direct calls and distinct caller/callee counts by C# method name or full signature, e.g. App.Caller.Run().")]
    public Task<CallGraph> CallGraph(string symbol, CancellationToken ct = default) => analyzer.CallGraphAsync(Repo, symbol, ct);

    [McpServerTool(Name = "diagnostics", UseStructuredContent = true, ReadOnly = true)]
    [Description("Report compiler and analyzer diagnostics on changed C# lines and new files.")]
    public async Task<DiagnosticsResult> Diagnostics(CancellationToken ct = default) => new(await FindingsAsync(ct));

    [McpServerTool(Name = "unused_symbols", UseStructuredContent = true, ReadOnly = true)]
    [Description("Find dead and unused C# symbols in the current diff.")]
    public async Task<DiagnosticsResult> UnusedSymbols(CancellationToken ct = default) =>
        new((await FindingsAsync(ct)).Where(f => f.Category == FindingCategory.Unused).ToArray());

    private async Task<IReadOnlyList<Finding>> FindingsAsync(CancellationToken ct = default) =>
        await analyzer.AnalyzeAsync(Repo, ct) ?? throw new McpException("No C# projects found.");
}

internal sealed record DiagnosticsResult(IReadOnlyList<Finding> Findings);
