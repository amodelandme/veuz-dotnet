using System.Text.RegularExpressions;
using Veuz.Server.FileSystem;

namespace Veuz.Server.AgentRunners;

/// <summary>
/// Resolves bundled workflow Skills strictly from <c>veuz-dotnet</c>'s own skills directory
/// so Skills are never copied into or read from arbitrary paths (ADR-0005).
/// </summary>
public sealed partial class BundledSkillCatalog
{
    private const string SkillFileName = "SKILL.md";
    private readonly string _skillsRoot;

    public BundledSkillCatalog(string? configuredDirectory)
    {
        var rawRoot = string.IsNullOrWhiteSpace(configuredDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "skills")
            : configuredDirectory;
        _skillsRoot = PathContainment.Canonicalize(rawRoot);
    }

    public async Task<SkillLoadResult> LoadAsync(IReadOnlyList<string>? skillIds, CancellationToken ct)
    {
        if (skillIds is null || skillIds.Count == 0)
        {
            return SkillLoadResult.Ok([]);
        }

        var skills = new List<BundledSkill>(skillIds.Count);
        foreach (var rawId in skillIds)
        {
            var id = rawId?.Trim() ?? string.Empty;
            if (!ValidSkillIdRegex().IsMatch(id))
            {
                return SkillLoadResult.Fail($"Invalid skill identifier '{rawId}'.");
            }

            if (!PathContainment.TryResolve(_skillsRoot, Path.Combine(id, SkillFileName), out var skillPath)
                || !File.Exists(skillPath))
            {
                return SkillLoadResult.Fail($"Bundled skill '{id}' was not found.");
            }

            var instructions = await File.ReadAllTextAsync(skillPath, ct);
            skills.Add(new BundledSkill(id, instructions));
        }

        return SkillLoadResult.Ok(skills);
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex ValidSkillIdRegex();
}

public sealed record SkillLoadResult(IReadOnlyList<BundledSkill> Skills, string? Error)
{
    public bool Success => Error is null;
    public static SkillLoadResult Ok(IReadOnlyList<BundledSkill> skills) => new(skills, null);
    public static SkillLoadResult Fail(string error) => new([], error);
}
