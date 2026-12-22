using System.Diagnostics.CodeAnalysis;
using Veuz.Server.FileSystem;

namespace Veuz.Server.TargetRepos;

/// <summary>
/// The local git repository <c>veuz-dotnet</c> is opened against (see GLOSSARY.md).
/// </summary>
public sealed record TargetRepo
{
    private TargetRepo(string rootPath) => RootPath = rootPath;
    internal Guid OpenId { get; } = Guid.NewGuid();

    /// <summary>Canonical absolute path of the repository root (the directory holding <c>.git</c>).</summary>
    public string RootPath { get; }

    /// <summary>Display name: the root folder's name.</summary>
    public string Name => Path.GetFileName(RootPath);

    /// <summary>
    /// Canonicalizes <paramref name="requestedPath"/> (repo-relative or absolute) and returns
    /// <c>false</c> if it resolves outside the repository root, including via symlinks.
    /// Every Target Repo file access must go through this method.
    /// </summary>
    public bool TryResolvePath(string requestedPath, [NotNullWhen(true)] out string? fullPath) =>
        PathContainment.TryResolve(RootPath, requestedPath, out fullPath);

    /// <summary>Repo-relative, forward-slash form of a path already resolved by <see cref="TryResolvePath"/>.</summary>
    public string ToRelativePath(string fullPath) =>
        Path.GetRelativePath(RootPath, fullPath).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Finds the git repository containing <paramref name="startPath"/> by walking up the
    /// directory tree, like <c>git rev-parse --show-toplevel</c>. Returns <c>null</c> when
    /// the path is not inside a git repository.
    /// </summary>
    public static TargetRepo? Discover(string startPath)
    {
        if (!Directory.Exists(startPath) && !File.Exists(startPath))
        {
            return null;
        }

        var directory = new DirectoryInfo(PathContainment.Canonicalize(startPath));
        while (directory is not null)
        {
            // `.git` is a directory in normal clones and a file in worktrees/submodules.
            var gitEntry = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(gitEntry) || File.Exists(gitEntry))
            {
                return new TargetRepo(directory.FullName);
            }

            directory = directory.Parent;
        }

        return null;
    }
}
