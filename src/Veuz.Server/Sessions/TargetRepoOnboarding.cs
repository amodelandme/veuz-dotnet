using Veuz.Server.TargetRepos;

namespace Veuz.Server.Sessions;

/// <summary>
/// Read-only inspection result describing whether a Target Repo needs greenfield onboarding
/// and which standard instruction/domain files already exist in place (ADR-0005).
/// </summary>
public sealed record OnboardingStatus(
    bool IsGreenfield,
    bool HasAgentsMd,
    bool HasClaudeMd,
    bool HasGlossaryMd,
    string? DocsDirectory);

internal static class TargetRepoOnboarding
{
    public static OnboardingStatus Inspect(TargetRepo repo)
    {
        var hasAgentsMd = FileExistsInRepo(repo, "AGENTS.md");
        var hasClaudeMd = FileExistsInRepo(repo, "CLAUDE.md");
        var hasGlossaryMd = FileExistsInRepo(repo, "GLOSSARY.md");
        var docsDirectory = FindDocsDirectory(repo);

        return new OnboardingStatus(
            IsGreenfield: !hasAgentsMd && !hasClaudeMd,
            HasAgentsMd: hasAgentsMd,
            HasClaudeMd: hasClaudeMd,
            HasGlossaryMd: hasGlossaryMd,
            DocsDirectory: docsDirectory);
    }

    private static bool FileExistsInRepo(TargetRepo repo, string relativePath) =>
        repo.TryResolvePath(relativePath, out var fullPath) && File.Exists(fullPath);

    private static string? FindDocsDirectory(TargetRepo repo)
    {
        foreach (var entry in Directory.EnumerateDirectories(repo.RootPath))
        {
            var name = Path.GetFileName(entry);
            if (string.Equals(name, "docs", StringComparison.OrdinalIgnoreCase)
                && repo.TryResolvePath(name, out _))
            {
                return name;
            }
        }

        return null;
    }
}
