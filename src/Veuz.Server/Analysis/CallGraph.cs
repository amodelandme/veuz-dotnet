using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal sealed class CallGraph(TargetRepo repo)
{
    private readonly Dictionary<string, GraphSymbol> _symbols = [];
    public IReadOnlyDictionary<string, GraphSymbol> Symbols => _symbols;

    public async Task IndexAsync(Project project, Compilation compilation, CancellationToken ct)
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
                if (node is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax)
                    || model.GetSymbolInfo(node, ct).Symbol is not IMethodSymbol target
                    || Owner(model, node, ct) is not { } caller) continue;
                var from = Add(caller);
                var to = Add(target.ReducedFrom ?? target);
                if (from == to) continue;
                Symbols[from].Connect(from, to, Symbols[to], null);
            }
        }
    }

    public (string SymbolId, string Fix) MarkViolation(SemanticModel model, SimpleNameSyntax name,
        ISymbol dependency, string ruleId, CancellationToken ct)
    {
        var call = name.Ancestors().FirstOrDefault(node => node switch
        {
            InvocationExpressionSyntax invocation => invocation.Expression.Span.Contains(name.Span),
            ObjectCreationExpressionSyntax creation => creation.Type.Span.Contains(name.Span),
            _ => false,
        });
        if (call is not null && model.GetSymbolInfo(call, ct).Symbol is IMethodSymbol method)
            dependency = method.ReducedFrom ?? method;

        var to = Add(dependency);
        var from = Owner(model, name, ct) is { } owner ? Add(owner) : to;
        if (from != to) Symbols[from].Connect(from, to, Symbols[to], ruleId);
        return (from, call is null ? SuggestedFix.ForReference(name, ct) : SuggestedFix.ForCall(call, "port", ct));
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
