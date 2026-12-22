using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.MSBuild;
using Veuz.Server.Cli;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal interface IRoslynAnalyzer : ICodeAnalyzer
{
    Task<bool> HasProjectsAsync(TargetRepo repo, CancellationToken ct = default);
    Task<CallGraph> CallGraphAsync(TargetRepo repo, string symbol, CancellationToken ct = default);
    Task<BoundaryResult> CheckBoundariesAsync(TargetRepo repo, IReadOnlyList<BoundaryRule> rules, CancellationToken ct = default);
}

internal sealed partial class RoslynAnalyzer(GitClient git, ICliProcessRunner runner) : IRoslynAnalyzer
{
    // Register before any method referencing MSBuild types is JIT compiled.
    private static readonly Lazy<bool> Sdk = new(() =>
    {
        if (!MSBuildLocator.IsRegistered) MSBuildLocator.RegisterDefaults();
        return true;
    });

    public async Task<bool> HasProjectsAsync(TargetRepo repo, CancellationToken ct = default) =>
        (await ProjectsAsync(repo, ct)).Count > 0;

    private async Task<HashSet<string>> ProjectsAsync(TargetRepo repo, CancellationToken ct = default)
    {
        var files = await git.ListFilesAsync(repo.RootPath, ":(icase)*.csproj", includeTracked: true, ct);
        var projects = new HashSet<string>();
        foreach (var file in files)
        {
            if (repo.TryResolvePath(file, out var path) && File.Exists(path)) projects.Add(path);
        }
        return projects;
    }

    public async Task<IReadOnlyList<Finding>?> AnalyzeAsync(TargetRepo repo, CancellationToken ct)
    {
        var diff = new AnalysisDiff(repo, git);
        var projects = await ProjectsAsync(repo, ct);
        if (projects.Count == 0) return null;

        await diff.LoadAsync(ct);
        var findings = new HashSet<Finding>();
        await foreach (var project in OpenProjectsAsync(repo, projects, ct))
        {
            var changed = project.Documents.Where(d => d.FilePath is { } path
                && diff.HasChanges(repo.ToRelativePath(path))).ToArray();
            if (changed.Length == 0) continue;
            var compilation = await project.GetCompilationAsync(ct)
                ?? throw new InvalidOperationException("Could not compile project.");
            var analyzers = project.AnalyzerReferences.SelectMany(r => r.GetAnalyzers(project.Language)).ToImmutableArray();
            var diagnostics = analyzers.IsEmpty ? compilation.GetDiagnostics(ct)
                : await compilation.WithAnalyzers(analyzers, project.AnalyzerOptions).GetAllDiagnosticsAsync(ct);

            foreach (var diagnostic in diagnostics)
            {
                if (diagnostic.IsSuppressed || diagnostic.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
                    || LocationOf(diagnostic.Location) is not { } location) continue;
                var category = diagnostic.Id switch
                {
                    "CS0168" or "CS0219" or "CS0169" or "CS0414" or "CS8321" or "IDE0051" or "CA1811" => FindingCategory.Unused,
                    _ => diagnostic.Descriptor.CustomTags.Contains(WellKnownDiagnosticTags.Compiler)
                        ? FindingCategory.Compiler : FindingCategory.Analyzer,
                };
                findings.Add(new(diagnostic.Id, diagnostic.Severity == DiagnosticSeverity.Error
                    ? FindingSeverity.Error : FindingSeverity.Warning,
                    category, diagnostic.GetMessage(), location));
            }

            foreach (var document in changed)
            {
                var root = await document.GetSyntaxRootAsync(ct);
                if (root is null) continue;
                var model = compilation.GetSemanticModel(root.SyntaxTree);
                foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (LocationOf(method.Identifier.GetLocation()) is not { } location
                        || model.GetDeclaredSymbol(method, ct) is not IMethodSymbol
                        { DeclaredAccessibility: Accessibility.Private, MethodKind: MethodKind.Ordinary } symbol
                        || symbol.GetAttributes().Length > 0 || symbol.Name == "Main") continue;

                    var references = await SymbolFinder.FindReferencesAsync(symbol, project.Solution, ct);
                    if (!references.Any(r => r.Locations.Any()))
                        findings.Add(new("VEUZ001", FindingSeverity.Warning, FindingCategory.Unused, $"Private method '{symbol.Name}' is unused.", location));
                }
            }
        }
        return findings.OrderBy(f => f.SourceLocation).ThenBy(f => f.Code).ToArray();

        string? LocationOf(Location location)
        {
            if (!location.IsInSource) return null;
            var span = location.GetLineSpan();
            if (!repo.TryResolvePath(span.Path, out var path)) return null;
            var file = repo.ToRelativePath(path);
            var line = span.StartLinePosition.Line + 1;
            return diff.Includes(file, line) ? $"{file}:{line}:{span.StartLinePosition.Character + 1}" : null;
        }
    }

    private IAsyncEnumerable<Project> OpenProjectsAsync(TargetRepo repo, HashSet<string> projects, CancellationToken ct = default)
    {
        _ = Sdk.Value;
        return LoadProjectsAsync(repo, projects, ct);
    }

    private async IAsyncEnumerable<Project> LoadProjectsAsync(
        TargetRepo repo, HashSet<string> projects, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await ProjectInputs.ValidateAsync(repo, projects, runner, ct);
        using var workspace = MSBuildWorkspace.Create();
        foreach (var path in projects)
        {
            if (!workspace.CurrentSolution.Projects.Any(p => p.FilePath == path))
                await workspace.OpenProjectAsync(path, cancellationToken: ct);
        }

        var failure = workspace.Diagnostics.FirstOrDefault(d => d.Kind == WorkspaceDiagnosticKind.Failure);
        if (failure is not null) throw new InvalidOperationException(failure.Message);

        foreach (var loaded in workspace.CurrentSolution.Projects)
        {
            if (loaded.FilePath is null || !repo.TryResolvePath(loaded.FilePath, out _)
                || loaded.Documents.Any(d => d.FilePath is null || !repo.TryResolvePath(d.FilePath, out _)))
                throw new InvalidDataException("Workspace includes files outside the Target Repo.");
        }

        foreach (var project in workspace.CurrentSolution.Projects)
        {
            if (project.FilePath is not null && projects.Contains(project.FilePath)) yield return project;
        }
    }
}
