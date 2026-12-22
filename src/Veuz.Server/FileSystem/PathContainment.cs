using System.Diagnostics.CodeAnalysis;

namespace Veuz.Server.FileSystem;

/// <summary>
/// Canonicalizes paths and enforces that they stay inside a root directory (the Target Repo
/// root today, the external Session root later).
/// </summary>
/// <remarks>
/// Canonical means: absolute, <c>.</c>/<c>..</c> segments collapsed, and every symbolic link
/// along the path replaced by its final target. Containment is checked both lexically and
/// after link resolution, so neither <c>../</c> tricks nor in-repo symlinks pointing elsewhere
/// can escape the root.
/// </remarks>
public static class PathContainment
{
    private const int MaxLinkDepth = 40; // same order of magnitude as the OS limit (ELOOP)

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>
    /// Resolves <paramref name="requestedPath"/> (relative to <paramref name="root"/>, or absolute)
    /// to a canonical path. Returns <c>false</c> when it falls outside <paramref name="root"/>.
    /// </summary>
    public static bool TryResolve(string root, string requestedPath, [NotNullWhen(true)] out string? resolvedPath)
    {
        resolvedPath = null;
        if (string.IsNullOrWhiteSpace(requestedPath) || requestedPath.Contains('\0'))
        {
            return false;
        }

        var canonicalRoot = Canonicalize(root);
        var lexicalPath = Path.GetFullPath(requestedPath, canonicalRoot);
        if (!IsWithin(canonicalRoot, lexicalPath))
        {
            return false;
        }

        string canonicalPath;
        try
        {
            canonicalPath = ResolveLinks(lexicalPath, depth: 0);
        }
        catch (IOException)
        {
            // Symlink loops (ELOOP / MaxLinkDepth) cannot be safely contained.
            return false;
        }

        if (!IsWithin(canonicalRoot, canonicalPath))
        {
            return false;
        }

        resolvedPath = canonicalPath;
        return true;
    }

    /// <summary>Returns the absolute, link-free form of <paramref name="path"/>.</summary>
    public static string Canonicalize(string path) =>
        Path.TrimEndingDirectorySeparator(ResolveLinks(Path.GetFullPath(path), depth: 0));

    private static bool IsWithin(string root, string candidate)
    {
        var trimmedRoot = Path.TrimEndingDirectorySeparator(root);
        var trimmedCandidate = Path.TrimEndingDirectorySeparator(candidate);
        if (string.Equals(trimmedRoot, trimmedCandidate, PathComparison))
        {
            return true;
        }

        // Compare against "root/" so "/repo-evil" is not treated as inside "/repo".
        var rootWithSeparator = trimmedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? trimmedRoot
            : trimmedRoot + Path.DirectorySeparatorChar;
        return trimmedCandidate.StartsWith(rootWithSeparator, PathComparison);
    }

    /// <summary>Walks <paramref name="fullPath"/> segment by segment, replacing each symlink with its final target.</summary>
    private static string ResolveLinks(string fullPath, int depth)
    {
        if (depth > MaxLinkDepth)
        {
            throw new IOException($"Too many levels of symbolic links resolving '{fullPath}'.");
        }

        var pathRoot = Path.GetPathRoot(fullPath) ?? string.Empty;
        var segments = fullPath[pathRoot.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = pathRoot;
        foreach (var segment in segments)
        {
            var next = Path.Combine(current, segment);
            FileSystemInfo entry = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (entry.LinkTarget is not null)
            {
                var target = entry.ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                {
                    // The target's own parent directories may contain links too.
                    next = ResolveLinks(Path.GetFullPath(target.FullName), depth + 1);
                }
            }

            current = next;
        }

        return current;
    }
}
