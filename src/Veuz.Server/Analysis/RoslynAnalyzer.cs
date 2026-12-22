using System.Collections.Immutable;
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
}

internal sealed class RoslynAnalyzer(GitClient git, ICliProcessRunner runner) : IRoslynAnalyzer
{
    // Register before any method referencing MSBuild types is JIT compiled.
    private static readonly Lazy<bool> Sdk = new(() =>
    {
        if (!MSBuildLocator.IsRegistered) MSBuildLocator.RegisterDefaults();
        return true;
    });

    public async Task<bool> HasProjectsAsync(TargetRepo repo, CancellationToken ct = default) =>
        (await ProjectsAsync(repo, ct)).Count > 0;

    private async Task<HashSet<string>> ProjectsAsync(TargetRepo repo, CancellationToken ct)
    {
        var files = await git.ListFilesAsync(repo.RootPath, ":(icase)*.csproj", includeTracked: true, ct);
        var projects = new HashSet<string>();
        foreach (var file in files)
        {
            if (repo.TryResolvePath(file, out var path) && File.Exists(path)) projects.Add(path);
        }
        return projects;
    }

    public async Task<AnalysisUpdate?> AnalyzeAsync(TargetRepo repo, BoundaryRule[] rules, CancellationToken ct)
    {
        var diff = new AnalysisDiff(repo, git);
        var projects = await ProjectsAsync(repo, ct);
        if (projects.Count == 0) return null;

        await ProjectInputs.ValidateAsync(repo, projects, runner, ct);
        _ = Sdk.Value;
        await diff.LoadAsync(ct);
        return await InspectAsync(repo, projects, diff, rules, ct);
    }

    private static async Task<AnalysisUpdate> InspectAsync(
        TargetRepo repo, HashSet<string> projects, AnalysisDiff diff, BoundaryRule[] rules, CancellationToken ct)
    {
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

        var findings = new HashSet<Finding>();
        var graph = new CallGraph(repo);
        var dependencies = new List<ProjectDependency>();
        foreach (var project in workspace.CurrentSolution.Projects)
        {
            if (project.FilePath is null || !projects.Contains(project.FilePath)) continue;
            foreach (var reference in project.ProjectReferences)
            {
                if (project.Solution.GetProject(reference.ProjectId) is { } target)
                    dependencies.Add(new(project.Name, target.Name, repo.ToRelativePath(project.FilePath)));
            }
            var changed = project.Documents.Where(d => d.FilePath is { } path
                && diff.HasChanges(repo.ToRelativePath(path))).ToArray();
            var compilation = await project.GetCompilationAsync(ct)
                ?? throw new InvalidOperationException("Could not compile project.");
            await graph.IndexAsync(project, compilation, ct);
            if (rules.Length > 0) await BoundaryChecks.InspectAsync(project, repo, rules, diff, findings, graph, ct);
            if (changed.Length == 0) continue;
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
                    category, diagnostic.GetMessage(), location, graph.SymbolAt(compilation, diagnostic.Location, ct),
                    SuggestedFix.For(diagnostic.Id, diagnostic.Location, ct)));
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
                        findings.Add(new("VEUZ001", FindingSeverity.Warning, FindingCategory.Unused, $"Private method '{symbol.Name}' is unused.", location,
                            graph.SymbolAt(compilation, method.Identifier.GetLocation(), ct),
                            SuggestedFix.For("VEUZ001", method.Identifier.GetLocation(), ct)));
                }
            }
        }
        return new(AnalysisStatus.Ready, findings.OrderBy(f => f.SourceLocation, StringComparer.Ordinal)
            .ThenBy(f => f.Code, StringComparer.Ordinal).ToArray(), rules, graph.Symbols) { ProjectDependencies = dependencies };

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
}
