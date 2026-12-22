using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal sealed record BoundaryRule(string Id, string Kind, string From, string To);
internal sealed record BoundaryViolation(string RuleId, string Symbol, string SourceLocation);
internal sealed record BoundaryResult(BoundaryViolation[] Violations);

internal sealed record CallEdge(string Caller, string Callee, string SourceLocation);
internal sealed record CallGraph(CallEdge[] Incoming, CallEdge[] Outgoing)
{
    public int IncomingCoupling => Incoming.Select(e => e.Caller).Distinct().Count();
    public int OutgoingCoupling => Outgoing.Select(e => e.Callee).Distinct().Count();
}

internal sealed partial class RoslynAnalyzer
{
    public async Task<CallGraph> CallGraphAsync(TargetRepo repo, string symbol, CancellationToken ct)
    {
        var incoming = new List<CallEdge>();
        var outgoing = new List<CallEdge>();
        await foreach (var (_, model, root) in DocumentsAsync(repo, ct))
        {
            foreach (var node in root.DescendantNodes().Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax))
            {
                ct.ThrowIfCancellationRequested();
                if (model.GetSymbolInfo(node, ct).Symbol is not IMethodSymbol target
                    || model.GetEnclosingSymbol(node.SpanStart, ct) is not { } caller) continue;
                var callee = (target.ReducedFrom ?? target).OriginalDefinition;
                var edge = new CallEdge(caller.ToDisplayString(), callee.ToDisplayString(), LocationOf(repo, node));
                if (symbol == callee.Name || symbol == edge.Callee) incoming.Add(edge);
                if (symbol == caller.Name || symbol == edge.Caller) outgoing.Add(edge);
            }
        }
        return new([.. incoming], [.. outgoing]);
    }

    public async Task<BoundaryResult> CheckBoundariesAsync(TargetRepo repo, BoundaryRule[] rules, CancellationToken ct)
    {
        if (rules is not { Length: > 0 } || rules.Any(r => r is null || r.Kind is not ("project" or "namespace")
            || string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.From) || string.IsNullOrWhiteSpace(r.To)))
            throw new ArgumentException("Specify id, kind (project or namespace), from and to for every rule.");

        var violations = new List<BoundaryViolation>();
        await foreach (var (project, model, root) in DocumentsAsync(repo, ct))
        {
            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                ct.ThrowIfCancellationRequested();
                var target = model.GetSymbolInfo(name, ct).Symbol;
                if (target is not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol))
                    continue;
                var source = model.GetEnclosingSymbol(name.SpanStart, ct);
                foreach (var rule in rules)
                {
                    var matches = rule.Kind == "project"
                        ? project.Name == rule.From && target.ContainingAssembly is { } assembly
                            && project.Solution.GetProject(assembly, ct)?.Name == rule.To
                        : InNamespace(source?.ContainingNamespace, rule.From) && InNamespace(target.ContainingNamespace, rule.To);
                    if (matches)
                        violations.Add(new(rule.Id, target.ToDisplayString(), LocationOf(repo, name)));
                }
            }
        }
        return new(violations.OrderBy(v => v.SourceLocation, StringComparer.Ordinal).ThenBy(v => v.RuleId, StringComparer.Ordinal).ToArray());
    }

    private static bool InNamespace(INamespaceSymbol? symbol, string prefix) =>
        symbol?.ToDisplayString() is { } name && (name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal));

    private async IAsyncEnumerable<(Project Project, SemanticModel Model, SyntaxNode Root)> DocumentsAsync(
        TargetRepo repo, [EnumeratorCancellation] CancellationToken ct)
    {
        var projects = await ProjectsAsync(repo, git, ct);
        await foreach (var project in OpenProjectsAsync(repo, projects, ct))
        {
            foreach (var document in project.Documents)
            {
                if (await document.GetSemanticModelAsync(ct) is { } model)
                    yield return (project, model, await model.SyntaxTree.GetRootAsync(ct));
            }
        }
    }

    private static string LocationOf(TargetRepo repo, SyntaxNode node)
    {
        var span = node.GetLocation().GetLineSpan();
        return $"{repo.ToRelativePath(span.Path)}:{span.StartLinePosition.Line + 1}:{span.StartLinePosition.Character + 1}";
    }
}
