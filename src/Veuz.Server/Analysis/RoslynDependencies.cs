using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

[JsonConverter(typeof(WireEnum<BoundaryKind>))]
internal enum BoundaryKind { Project = 1, Namespace }

internal sealed record BoundaryRule(string Id, BoundaryKind Kind, string From, string To);
internal sealed record BoundaryViolation(string RuleId, string Symbol, string SourceLocation);
internal sealed record BoundaryResult(IReadOnlyList<BoundaryViolation> Violations);

internal sealed record CallEdge(string Caller, string Callee, string SourceLocation);
internal sealed record CallGraph(IReadOnlyList<CallEdge> Incoming, IReadOnlyList<CallEdge> Outgoing)
{
    public int IncomingCoupling => Incoming.Select(e => e.Caller).Distinct().Count();
    public int OutgoingCoupling => Outgoing.Select(e => e.Callee).Distinct().Count();
}

internal sealed partial class RoslynAnalyzer
{
    public async Task<CallGraph> CallGraphAsync(TargetRepo repo, string symbol, CancellationToken ct = default)
    {
        var incoming = new List<CallEdge>();
        var outgoing = new List<CallEdge>();
        var projects = await ProjectsAsync(repo, ct);
        await foreach (var project in OpenProjectsAsync(repo, projects, ct))
        await foreach (var (model, root) in DocumentsAsync(project, ct))
        {
            foreach (var node in root.DescendantNodes().Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax))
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

    public async Task<BoundaryResult> CheckBoundariesAsync(TargetRepo repo, IReadOnlyList<BoundaryRule> rules, CancellationToken ct = default)
    {
        var violations = new List<BoundaryViolation>();
        var projects = await ProjectsAsync(repo, ct);
        await foreach (var project in OpenProjectsAsync(repo, projects, ct))
        {
            foreach (var rule in rules.Where(r => r.Kind == BoundaryKind.Project && r.From == project.Name))
            {
                if (project.ProjectReferences.Any(r => project.Solution.GetProject(r.ProjectId)?.Name == rule.To)
                    && project.FilePath is { } path)
                    violations.Add(new(rule.Id, rule.To, repo.ToRelativePath(path)));
            }

            await foreach (var (model, root) in DocumentsAsync(project, ct))
            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                ct.ThrowIfCancellationRequested();
                var target = model.GetSymbolInfo(name, ct).Symbol;
                if (target is not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol))
                    continue;
                var source = model.GetEnclosingSymbol(name.SpanStart, ct);
                foreach (var rule in rules)
                {
                    var matches = rule.Kind == BoundaryKind.Project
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

    private static async IAsyncEnumerable<(SemanticModel Model, SyntaxNode Root)> DocumentsAsync(
        Project project, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var document in project.Documents)
        {
            if (await document.GetSemanticModelAsync(ct) is { } model)
                yield return (model, await model.SyntaxTree.GetRootAsync(ct));
        }
    }

    private static string LocationOf(TargetRepo repo, SyntaxNode node)
    {
        var span = node.GetLocation().GetLineSpan();
        return $"{repo.ToRelativePath(span.Path)}:{span.StartLinePosition.Line + 1}:{span.StartLinePosition.Character + 1}";
    }
}
