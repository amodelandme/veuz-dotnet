using System.Diagnostics.CodeAnalysis;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Docs;

/// <summary>Summary metadata for a Target Repo document surfaced in Stage 1.</summary>
public sealed record DocSummary(string Path, string Name, string Kind);

/// <summary>
/// Discovers and validates <c>GLOSSARY.md</c> and Markdown documents under <c>docs/</c> or
/// <c>Docs/</c> inside the active Target Repo without writing any metadata into the repo.
/// </summary>
internal static class TargetRepoDocs
{
    public const string GlossaryFileName = "GLOSSARY.md";

    public static IReadOnlyList<string> FindDocsDirectories(TargetRepo repo)
    {
        var dirs = new List<string>();
        foreach (var entry in Directory.EnumerateDirectories(repo.RootPath))
        {
            var dirName = Path.GetFileName(entry);
            if (!string.Equals(dirName, "docs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (repo.TryResolvePath(dirName, out var canonical)
                && string.Equals(Path.GetFileName(canonical), dirName, StringComparison.OrdinalIgnoreCase))
            {
                dirs.Add(canonical);
            }
        }

        return dirs;
    }

    public static IReadOnlyList<DocSummary> ListDocuments(TargetRepo repo)
    {
        var seen = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var results = new List<DocSummary>();

        if (repo.TryResolvePath(GlossaryFileName, out var glossaryPath) && File.Exists(glossaryPath))
        {
            if (seen.Add(glossaryPath))
            {
                var rel = repo.ToRelativePath(glossaryPath);
                results.Add(new DocSummary(rel, Path.GetFileName(glossaryPath), "glossary"));
            }
        }

        // Support both `docs/` and `Docs/` on case-sensitive filesystems.
        foreach (var docsDir in FindDocsDirectories(repo))
        {
            CollectMarkdownFiles(repo, docsDir, seen, results);
        }

        return results
            .OrderBy(d => KindOrder(d.Kind))
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool TryResolveAllowedDoc(
        TargetRepo repo,
        string requestedPath,
        [NotNullWhen(true)] out string? fullPath,
        [NotNullWhen(true)] out string? relativePath)
    {
        fullPath = null;
        relativePath = null;

        if (!repo.TryResolvePath(requestedPath, out var resolved))
        {
            return false;
        }

        var rel = repo.ToRelativePath(resolved);
        if (!IsAllowedDocRelativePath(rel))
        {
            return false;
        }

        fullPath = resolved;
        relativePath = rel;
        return true;
    }

    public static bool IsAllowedDocRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/');
        var glossaryComparison = OperatingSystem.IsLinux()
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(normalized, GlossaryFileName, glossaryComparison))
        {
            return true;
        }

        if (!normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var slashIndex = normalized.IndexOf('/');
        if (slashIndex <= 0)
        {
            return false;
        }

        var topDir = normalized[..slashIndex];
        if (!string.Equals(topDir, "docs", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !normalized.Split('/').Any(segment => segment.StartsWith('.'));
    }

    private static void CollectMarkdownFiles(
        TargetRepo repo,
        string directoryPath,
        HashSet<string> seen,
        List<DocSummary> results)
    {
        foreach (var file in Directory.EnumerateFiles(directoryPath, "*.md", SearchOption.TopDirectoryOnly))
        {
            var rawRel = Path.GetRelativePath(repo.RootPath, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!repo.TryResolvePath(rawRel, out var canonical) || !File.Exists(canonical))
            {
                continue;
            }

            // Also reject symlinks that stay inside the repo but point outside docs/ or GLOSSARY.md.
            var rel = repo.ToRelativePath(canonical);
            if (!IsAllowedDocRelativePath(rel) || !seen.Add(canonical))
            {
                continue;
            }

            results.Add(new DocSummary(rel, Path.GetFileName(canonical), ClassifyKind(rel)));
        }

        foreach (var subDir in Directory.EnumerateDirectories(directoryPath))
        {
            var name = Path.GetFileName(subDir);
            if (name.StartsWith('.'))
            {
                continue;
            }

            var rawRel = Path.GetRelativePath(repo.RootPath, subDir).Replace(Path.DirectorySeparatorChar, '/');
            if (!repo.TryResolvePath(rawRel, out var canonicalSubDir))
            {
                continue;
            }

            var subRel = repo.ToRelativePath(canonicalSubDir);
            var slashIndex = subRel.IndexOf('/');
            var topDir = slashIndex > 0 ? subRel[..slashIndex] : subRel;
            if (!string.Equals(topDir, "docs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CollectMarkdownFiles(repo, canonicalSubDir, seen, results);
        }
    }

    private static string ClassifyKind(string relativePath)
    {
        if (string.Equals(relativePath, GlossaryFileName, StringComparison.OrdinalIgnoreCase))
        {
            return "glossary";
        }

        var segments = relativePath.Split('/');
        if (segments.Length >= 3 && string.Equals(segments[1], "adr", StringComparison.OrdinalIgnoreCase))
        {
            return "adr";
        }

        return Path.GetFileName(relativePath).Contains("adr", StringComparison.OrdinalIgnoreCase)
            ? "adr"
            : "doc";
    }

    private static int KindOrder(string kind) => kind switch
    {
        "glossary" => 0,
        "adr" => 1,
        _ => 2,
    };
}
