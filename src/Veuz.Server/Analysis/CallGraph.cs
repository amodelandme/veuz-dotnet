using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal sealed class CallGraph(TargetRepo repo, IReadOnlyList<IConfigurationSection> rules)
{
    private readonly Dictionary<string, GraphSymbol> _symbols = [];
    public IReadOnlyDictionary<string, GraphSymbol> Symbols => _symbols;

    public async Task IndexAsync(Project project, Compilation compilation, ISet<Finding> findings,
        Func<Location, string?> changedLocation, CancellationToken ct)
    {
        foreach (var document in project.Documents)
        {
            if (await document.GetSyntaxRootAsync(ct) is not { } root) continue;
            var model = compilation.GetSemanticModel(root.SyntaxTree);
            foreach (var node in root.DescendantNodes())
            {
                ct.ThrowIfCancellationRequested();
                if (node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or PropertyDeclarationSyntax)
                {
                    if (model.GetDeclaredSymbol(node, ct) is { } declared) Add(declared);
                }
                if (node is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax)
                    || model.GetSymbolInfo(node, ct).Symbol is not IMethodSymbol target
                    || Owner(model, node, ct) is not { } caller) continue;
                var from = Add(caller);
                var to = Add(target.ReducedFrom ?? target);
                if (from == to) continue;
                var rule = rules.FirstOrDefault(r => Matches(caller, r["FromNamespace"], r["FromAssembly"])
                    && Matches(target.ReducedFrom ?? target, r["ToNamespace"], r["ToAssembly"]));
                Symbols[from].Connect(from, to, Symbols[to], rule?.Key);
                if (rule is not null && changedLocation(node.GetLocation()) is { } location)
                {
                    findings.Add(new(rule.Key, FindingSeverity.Error, FindingCategory.Architecture,
                        $"{Symbols[from].Label} must not call {Symbols[to].Label}.", location, from,
                        SuggestedFix.ForCall(node, rule["ReplacementReceiver"] ?? "port", ct)));
                }
            }
        }
    }

    private static bool Matches(ISymbol symbol, string? prefix, string? assembly)
    {
        var ns = symbol.ContainingNamespace.ToDisplayString();
        return (assembly is not null || prefix is not null)
            && (assembly is null || symbol.ContainingAssembly.Name == assembly)
            && (prefix is null || ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal));
    }

    public string? SymbolAt(Compilation compilation, Location location, CancellationToken ct)
    {
        if (location.SourceTree is not { } tree) return null;
        var node = tree.GetRoot(ct).FindNode(location.SourceSpan, getInnermostNodeForTie: true);
        return Owner(compilation.GetSemanticModel(tree), node, ct) is { } owner ? Add(owner) : null;
    }

    private static ISymbol? Owner(SemanticModel model, SyntaxNode node, CancellationToken ct)
    {
        foreach (var parent in node.AncestorsAndSelf())
            if (parent is MemberDeclarationSyntax or LocalFunctionStatementSyntax or VariableDeclaratorSyntax
                && model.GetDeclaredSymbol(parent, ct) is { } symbol
                && symbol is IMethodSymbol or IPropertySymbol or INamedTypeSymbol or IFieldSymbol)
                return symbol;
        return model.GetEnclosingSymbol(node.SpanStart, ct) as IMethodSymbol;
    }

    private string Add(ISymbol symbol)
    {
        symbol = symbol.OriginalDefinition;
        var source = symbol.Locations.FirstOrDefault(l => l.IsInSource)?.GetLineSpan();
        string? location = null;
        if (source is { } span && repo.TryResolvePath(span.Path, out var path))
            location = $"{repo.ToRelativePath(path)}:{span.StartLinePosition.Line + 1}:{span.StartLinePosition.Character + 1}";
        var label = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var key = symbol.ContainingAssembly.Identity + ":" + (symbol.GetDocumentationCommentId() ?? label + location);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        if (!_symbols.TryGetValue(id, out var entry)) _symbols.Add(id, new(label, location));
        else if (entry.SourceLocation is null && location is not null) _symbols[id] = entry with { SourceLocation = location };
        return id;
    }
}
