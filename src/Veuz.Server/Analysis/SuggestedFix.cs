using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Veuz.Server.Analysis;

internal static class SuggestedFix
{
    public static string? For(string code, Location location, CancellationToken ct)
    {
        var tree = location.SourceTree!;
        var node = tree.GetRoot(ct).FindNode(location.SourceSpan, getInnermostNodeForTie: true);
        if (code == "CS1002") return Preview(tree, location.SourceSpan, ";", ct);
        if (code is "CS0168" or "CS0219" or "CS0169" or "CS0414"
            && node.FirstAncestorOrSelf<VariableDeclarationSyntax>() is { Variables.Count: 1 } declaration
            && declaration.Parent is LocalDeclarationStatementSyntax or FieldDeclarationSyntax
            && declaration.Variables[0].Initializer?.Value is null or LiteralExpressionSyntax)
            return Preview(tree, declaration.Parent.Span, "", ct);

        if (code == "CS8321" && node.FirstAncestorOrSelf<LocalFunctionStatementSyntax>() is { } local)
            return Preview(tree, local.Span, "", ct);
        if (node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method)
        {
            if (code is "VEUZ001" or "IDE0051" or "CA1811") return Preview(tree, method.Span, "", ct);
            if (code == "CA1822") return Preview(tree, new(method.ReturnType.SpanStart, 0), "static ", ct);
        }
        return null;
    }

    public static string ForReference(SimpleNameSyntax name, CancellationToken ct)
    {
        var reference = name.AncestorsAndSelf().OfType<NameSyntax>().Last();
        return Preview(name.SyntaxTree, reference.Span, $"I{name}", ct);
    }

    public static string ForCall(SyntaxNode call, string receiver, CancellationToken ct)
    {
        if (call is InvocationExpressionSyntax invocation)
        {
            var expression = invocation.Expression;
            if (expression is MemberBindingExpressionSyntax
                && invocation.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>() is { } conditional)
                return Preview(call.SyntaxTree, conditional.Expression.Span, receiver, ct);
            if (expression is MemberAccessExpressionSyntax member)
                return Preview(call.SyntaxTree, member.Expression.Span, receiver, ct);
            return Preview(call.SyntaxTree, expression.Span, $"{receiver}.{expression}", ct);
        }
        var creation = (BaseObjectCreationExpressionSyntax)call;
        if (creation.Initializer is not null)
        {
            // Preserve initializer semantics by suggesting a substitute implementation type.
            var end = creation.ArgumentList?.SpanStart ?? creation.Initializer.SpanStart;
            return Preview(call.SyntaxTree, TextSpan.FromBounds(call.SpanStart, end), $"new {receiver}", ct);
        }
        return Preview(call.SyntaxTree, call.Span, $"{receiver}.Create{creation.ArgumentList?.ToString() ?? "()"}", ct);
    }

    private static string Preview(SyntaxTree tree, TextSpan span, string replacement, CancellationToken ct)
    {
        var text = tree.GetText(ct);
        var start = text.Lines.GetLineFromPosition(span.Start);
        var end = text.Lines.GetLineFromPosition(span.End);
        var before = text.ToString(TextSpan.FromBounds(start.Start, end.End));
        var after = before.Remove(span.Start - start.Start, span.Length).Insert(span.Start - start.Start, replacement);
        var removed = "-" + before.ReplaceLineEndings("\n-");
        var added = string.IsNullOrWhiteSpace(after) ? "" : "\n+" + after.ReplaceLineEndings("\n+");
        return $"@@ -{start.LineNumber + 1},{end.LineNumber - start.LineNumber + 1} +{start.LineNumber + 1},{(added.Length == 0 ? 0 : 1)} @@\n{removed}{added}";
    }
}
