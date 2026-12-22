using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal static class BoundaryChecks
{
    public static async Task InspectAsync(Project project, TargetRepo repo, BoundaryRule[] rules, AnalysisDiff diff,
        HashSet<Finding> findings, CallGraph graph, CancellationToken ct)
    {
        foreach (var document in project.Documents)
        {
            if (document.FilePath is null || !repo.TryResolvePath(document.FilePath, out var path)) continue;
            var file = repo.ToRelativePath(path);
            var root = await document.GetSyntaxRootAsync(ct);
            var model = await document.GetSemanticModelAsync(ct);
            if (root is null || model is null) continue;
            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                ct.ThrowIfCancellationRequested();
                var symbol = model.GetSymbolInfo(name, ct).Symbol;
                if (symbol is not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol)
                    || symbol is IErrorTypeSymbol || symbol.ContainingAssembly is not { } assembly) continue;

                var owner = model.GetEnclosingSymbol(name.SpanStart, ct);
                var sourceNamespace = owner as INamespaceSymbol ?? owner?.ContainingNamespace;
                var position = name.GetLocation().GetLineSpan().StartLinePosition;
                if (project.Solution.GetProject(assembly, ct) is { } target && project.Id != target.Id)
                    Check("project", project.Name, target.Name);
                if (sourceNamespace is { IsGlobalNamespace: false } && symbol.ContainingNamespace is { IsGlobalNamespace: false } ns)
                    Check("namespace", sourceNamespace.ToDisplayString(), ns.ToDisplayString());

                void Check(string scope, string from, string to)
                {
                    if (from == to) return;
                    foreach (var group in rules.Where(r => r.Scope == scope && r.Matches(from, r.From)).GroupBy(r => r.From))
                    {
                        var forbidden = group.Where(r => r.Action == "forbid" && r.Matches(to, r.To)).ToArray();
                        if (forbidden.Length == 0 && group.First().Matches(to, group.Key)) continue;
                        var allowed = group.Where(r => r.Action == "allow").ToArray();
                        if (forbidden.Length == 0 && allowed.Any(r => r.Matches(to, r.To))) continue;
                        foreach (var rule in forbidden.Length > 0 ? forbidden : allowed)
                        {
                            var (symbolId, fix) = graph.MarkViolation(model, name, symbol, rule.Id, ct);
                            findings.Add(new(rule.Id, FindingSeverity.Error, FindingCategory.Architecture,
                                $"{scope} {from} must not depend on {to} ({symbol.Name}).",
                                $"{file}:{position.Line + 1}:{position.Character + 1}", symbolId, fix,
                                diff.Includes(file, position.Line + 1)));
                        }
                    }
                }
            }
        }
    }
}
